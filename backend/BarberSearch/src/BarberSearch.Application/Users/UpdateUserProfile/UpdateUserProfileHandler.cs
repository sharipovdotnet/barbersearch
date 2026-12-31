using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Common.ValueObjects;
using BarberSearch.Domain.Users;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.Users.UpdateUserProfile;

/// <summary>
/// Обработчик команды <see cref="UpdateUserProfileCommand"/>.
/// </summary>
public class UpdateUserProfileHandler : ICommandHandler<UpdateUserProfileCommand>
{
    private readonly IUserRepository _repository;
    private readonly ICurrentUser _currentUser;
    private readonly ILogger<UpdateUserProfileHandler> _logger;

    public UpdateUserProfileHandler(
        IUserRepository repository,
        ICurrentUser currentUser,
        ILogger<UpdateUserProfileHandler> logger)
    {
        _repository = repository;
        _currentUser = currentUser;
        _logger = logger;
    }

    /// <summary>
    /// Загружает пользователя, применяет к нему изменение и сохраняет агрегат.
    /// </summary>
    public async Task<UnitResult<Failure>> Handle(
        UpdateUserProfileCommand command,
        CancellationToken cancellationToken)
    {
        var userResult = await _repository.GetByIdAsync(command.UserId, cancellationToken);
        if (userResult.IsFailure)
        {
            return userResult.Error;
        }

        var user = userResult.Value;

        var allowed = _currentUser.EnsureCanManage(user.Id);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        // Проверка версии после владения и до мутации: совпала — обычная правка; не совпала,
        // но запрошенное состояние уже равно текущему после нормализации (телефон и имя
        // Telegram — object-значения, аватар — trim/пустое → null) — успех без записи и без сдвига UpdatedAt;
        // иначе — 409. При невалидном вводе сравнение не срабатывает и домен вернёт свой 400.
        if (command.ExpectedUpdatedAt is { } expected && expected != user.UpdatedAt)
        {
            if (IsSameProfile(user, command))
            {
                return UnitResult.Success<Failure>();
            }

            return new Failure(Error.Conflict(
                ApiErrorCodes.User.UpdateConcurrencyConflict,
                "The user profile was modified by another request. Reload it and retry."));
        }

        var updated = user.UpdateProfile(
            command.FirstName,
            command.LastName,
            command.PhoneNumber,
            command.AvatarUrl,
            telegramUsername: command.TelegramUsername,
            maxUsername: command.MaxUsername);
        if (updated.IsFailure)
        {
            return updated.Error;
        }

        var saved = await _repository.UpdateAsync(user, cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        _logger.LogInformation("User {UserId} profile has been updated.", user.Id);

        return UnitResult.Success<Failure>();
    }

    /// <summary>
    /// Равно ли запрошенное состояние профиля текущему после нормализации домена.
    /// </summary>
    private static bool IsSameProfile(User user, UpdateUserProfileCommand command)
    {
        if (!string.Equals(user.FirstName, command.FirstName, StringComparison.Ordinal)
            || !string.Equals(user.LastName, command.LastName, StringComparison.Ordinal))
        {
            return false;
        }

        var phoneNumberError = PhoneNumber.Validate(
            command.PhoneNumber,
            "user.updateProfile.phoneNumber",
            nameof(command.PhoneNumber),
            out var parsedPhoneNumber);
        if (phoneNumberError is not null || user.PhoneNumber != parsedPhoneNumber)
        {
            return false;
        }

        // null — «не менять»: старое значение не участвует в сравнении. Непустое значение
        // сравнивается в каноническом виде; недопустимое не считается тем же состоянием,
        // чтобы домен вернул свою ошибку валидации, а не успех без записи.
        if (command.TelegramUsername is not null)
        {
            var telegramUsernameError = TelegramUsername.Validate(
                command.TelegramUsername,
                "user.updateProfile.telegramUsername",
                nameof(command.TelegramUsername),
                out var parsedTelegramUsername);
            if (telegramUsernameError is not null || user.TelegramUsername != parsedTelegramUsername)
            {
                return false;
            }
        }

        if (command.MaxUsername is not null)
        {
            var maxUsernameError = MaxUsername.Validate(
                command.MaxUsername,
                "user.updateProfile.maxUsername",
                nameof(command.MaxUsername),
                out var parsedMaxUsername);
            if (maxUsernameError is not null || user.MaxUsername != parsedMaxUsername)
            {
                return false;
            }
        }

        var avatarUrl = string.IsNullOrWhiteSpace(command.AvatarUrl)
            ? null
            : command.AvatarUrl.Trim();

        return string.Equals(user.AvatarUrl, avatarUrl, StringComparison.Ordinal);
    }
}
