using BarberSearch.Application.Abstractions;
using BarberSearch.Application.BarberProfiles;
using BarberSearch.Application.Common;
using BarberSearch.Application.Users;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain;
using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.BarberProfiles.ValueObjects;
using BarberSearch.Domain.Users;
using BarberSearch.Domain.Users.ValueObjects;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.Salons.AddSalonBarberByEmail;

/// <summary>
/// Обработчик команды <see cref="AddSalonBarberByEmailCommand"/>.
/// </summary>
/// <remarks>
/// Прикреплять барберов может владелец салона и администратор
/// (<c>EnsureCanManageSalon</c>); чужой салон — <c>403 auth.forbidden</c>.
/// <para>
/// Email — точка входа вместо идентификатора профиля: заявка барбера уже одобрена,
/// но онбординг не завершён, поэтому строки <c>barber_profiles</c> ещё нет и поиск
/// кандидатов по email его не находит. Если профиль есть, он прикрепляется как в
/// <c>AddSalonBarber</c>; если нет — создаётся минимальный профиль
/// (<c>is_verified = false</c>, <c>is_active = true</c>) с именем из имени пользователя.
/// </para>
/// <para>
/// Порядок проверок: салон (<c>404</c>) → доступ (<c>403</c>) → email (<c>400</c>) →
/// пользователь (<c>404</c>) → роль (<c>409 salon.barbers.notBarber</c>) → активность
/// аккаунта (<c>409 salon.barbers.accountInactive</c>) → профиль (если есть: inactive
/// <c>409</c>, duplicate <c>409</c>) → создание профиля и привязка.
/// </para>
/// <para>
/// Всё чтение и запись идут в одной транзакции: при любом отказе не остаётся ни нового
/// профиля, ни привязки. Новый профиль сразу привязывается к пользователю
/// (<c>User.LinkBarberProfile</c>) — иначе кабинет барбера не нашёл бы его и повторное
/// создание профиля упёрлось бы в уникальный индекс. Email в журнал не пишется: это ПДн.
/// </remarks>
public sealed class AddSalonBarberByEmailHandler : ICommandHandler<AddSalonBarberByEmailCommand>
{
    private readonly ISalonRepository _salons;
    private readonly IBarberProfileRepository _profiles;
    private readonly IUserRepository _users;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly ILogger<AddSalonBarberByEmailHandler> _logger;

    public AddSalonBarberByEmailHandler(
        ISalonRepository salons,
        IBarberProfileRepository profiles,
        IUserRepository users,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        ILogger<AddSalonBarberByEmailHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(salons);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(logger);

        _salons = salons;
        _profiles = profiles;
        _users = users;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _logger = logger;
    }

    public async Task<UnitResult<Failure>> Handle(
        AddSalonBarberByEmailCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var attachedProfileId = Guid.Empty;
        var attachedUserId = Guid.Empty;
        var profileCreated = false;

        var result = await _unitOfWork.ExecuteAsync(async token =>
        {
            var salonResult = await _salons.GetByIdAsync(command.SalonId, token);
            if (salonResult.IsFailure)
            {
                return salonResult.Error;
            }

            var salon = salonResult.Value;

            var allowed = _currentUser.EnsureCanManageSalon(salon);
            if (allowed.IsFailure)
            {
                return allowed.Error;
            }

            // Валидация после проверки доступа: чужой салон получает 403, а не подсказку
            // о формате email. Разбор и нормализация — доменным объектом-значением.
            var emailError = Email.Validate(
                command.Email,
                ApiErrorCodes.Salon.BarberEmailInvalid,
                nameof(command.Email),
                out var email);
            if (emailError is not null)
            {
                return new Failure(emailError);
            }

            var userResult = await _users.GetByEmailAsync(email!.Value, token);
            if (userResult.IsFailure)
            {
                // Репозиторий отвечает user.notFound; контракт этой ручки — свой код:
                // клиент различает «нет такого пользователя» и «не барбер».
                if (userResult.Error.Errors.Any(error => error.Type == ErrorType.NOT_FOUND))
                {
                    return new Failure(Error.NotFound(
                        ApiErrorCodes.Salon.BarberEmailNotFound,
                        "User with the specified email was not found."));
                }

                return userResult.Error;
            }

            var user = userResult.Value;

            if (user.Role != UserRole.Barber)
            {
                return new Failure(Error.Conflict(
                    ApiErrorCodes.Salon.BarberNotBarber,
                    "The user with the specified email is not a barber."));
            }

            if (!user.IsActive)
            {
                return new Failure(Error.Conflict(
                    ApiErrorCodes.Salon.BarberAccountInactive,
                    "The user account with the specified email is disabled."));
            }

            var profileResult = await _profiles.GetWithSalonsByUserIdAsync(user.Id, token);
            if (profileResult.IsFailure)
            {
                return profileResult.Error;
            }

            var profile = profileResult.Value;

            if (profile is not null)
            {
                if (!profile.IsActive)
                {
                    return new Failure(Error.Conflict(
                        ApiErrorCodes.Salon.BarberInactive,
                        "An inactive barber profile cannot be attached to a salon."));
                }

                var linked = profile.AddSalon(salon.Id, isPrimary: profile.Salons.Count == 0);
                if (linked.IsFailure)
                {
                    return linked.Error;
                }

                var updated = await _profiles.UpdateAsync(profile, token);
                if (updated.IsFailure)
                {
                    return updated.Error;
                }

                // Профиль, найденный по user_id, уже принадлежит этому пользователю.
                // Привязку лечим только когда её нет: чужой профиль в поле не подставляем.
                if (user.BarberProfileId is null)
                {
                    var userLinked = user.LinkBarberProfile(profile.Id);
                    if (userLinked.IsFailure)
                    {
                        return userLinked.Error;
                    }

                    var userSaved = await _users.UpdateAsync(user, token);
                    if (userSaved.IsFailure)
                    {
                        return userSaved.Error;
                    }
                }

                attachedProfileId = profile.Id;
                attachedUserId = user.Id;

                return UnitResult.Success<Failure>();
            }

            var created = BarberProfile.Create(
                userId: user.Id,
                displayName: BuildDisplayName(user, email.Value),
                yearsOfExperience: Constants.MIN_YEARS_OF_EXPERIENCE,
                bio: null,
                languages: null,
                certificatesAndTraining: null,
                achievements: null,
                paymentMethods: null,
                communicationFormat: null,
                goodies: null,
                latePolicy: null);
            if (created.IsFailure)
            {
                return created.Error;
            }

            profile = created.Value;

            var attached = profile.AddSalon(salon.Id, isPrimary: true);
            if (attached.IsFailure)
            {
                return attached.Error;
            }

            var added = await _profiles.AddAsync(profile, token);
            if (added.IsFailure)
            {
                return added.Error;
            }

            var linkedUser = user.LinkBarberProfile(profile.Id);
            if (linkedUser.IsFailure)
            {
                return linkedUser.Error;
            }

            var savedUser = await _users.UpdateAsync(user, token);
            if (savedUser.IsFailure)
            {
                return savedUser.Error;
            }

            attachedProfileId = profile.Id;
            attachedUserId = user.Id;
            profileCreated = true;

            return UnitResult.Success<Failure>();
        }, cancellationToken);

        if (result.IsFailure)
        {
            return result;
        }

        _logger.LogInformation(
            "Barber profile {BarberProfileId} of user {UserId} has been attached to salon {SalonId} by email (created: {ProfileCreated}).",
            attachedProfileId,
            attachedUserId,
            command.SalonId,
            profileCreated);

        return UnitResult.Success<Failure>();
    }

    /// <summary>
    /// Отображаемое имя минимального профиля: имя и фамилия пользователя, а если они пусты —
    /// локальная часть email. Результат обрезается до предела <see cref="DisplayName"/>:
    /// имя пользователя не ограничено доменным пределом профиля, а пустое имя в старых
    /// строках допустимо.
    /// </summary>
    /// <param name="user">Владелец будущего профиля.</param>
    /// <param name="email">Канонический email — источник запасного имени.</param>
    private static string BuildDisplayName(User user, string email)
    {
        var name = string.Join(
            ' ',
            new[] { user.FirstName?.Trim(), user.LastName?.Trim() }
                .Where(part => !string.IsNullOrWhiteSpace(part)));

        if (string.IsNullOrWhiteSpace(name))
        {
            var at = email.IndexOf('@');
            name = at > 0 ? email[..at] : email;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            name = email;
        }

        name = name.Trim();

        return name.Length > DisplayName.MAX_LENGTH
            ? name[..DisplayName.MAX_LENGTH].TrimEnd()
            : name;
    }
}
