using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Common;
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
    /// <summary>
    /// Публичный код ошибки нарушения правила «ровно одно имя Telegram или MAX».
    /// </summary>
    private const string USERNAME_REQUIRED_CODE = "user.updateProfile.usernameRequired";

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
        // Telegram — object-значения, аватар — trim/пустое → null) и итоговые имена содержат
        // ровно одно имя — успех без записи и без сдвига UpdatedAt; иначе — 409. При невалидном
        // вводе сравнение не срабатывает и домен вернёт свой 400.
        if (command.ExpectedUpdatedAt is { } expected && expected != user.UpdatedAt)
        {
            if (IsSameProfile(user, command))
            {
                return UnitResult.Success<Failure>();
            }

            // Нарушение правила «ровно одно имя» (ни одного или оба) — ошибка самого запроса,
            // а не устаревшая версия: пусть доменное обновление вернёт свою ошибку валидации,
            // а не 409.
            if (TryResolveFinalUsernames(
                    user,
                    command,
                    out var finalTelegramUsername,
                    out var finalMaxUsername)
                && MessengerUsernames.ExactlyOneError(
                    USERNAME_REQUIRED_CODE,
                    finalTelegramUsername,
                    finalMaxUsername) is not null)
            {
                var invalid = user.UpdateProfile(
                    command.FirstName,
                    command.LastName,
                    command.PhoneNumber,
                    command.AvatarUrl,
                    telegramUsername: command.TelegramUsername,
                    maxUsername: command.MaxUsername);

                return invalid.Error;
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

        // Сравниваются итоговые имена после тех же правил, что у домена: null — «не менять»,
        // непустое значение — в каноническом виде. Профиль, где итоговые имена не дают ровно
        // одного имени, не является корректным no-op: иначе успех без записи обошёл бы новое
        // требование.
        if (!TryResolveFinalUsernames(
                user,
                command,
                out var telegramUsername,
                out var maxUsername)
            || MessengerUsernames.ExactlyOneError(
                USERNAME_REQUIRED_CODE,
                telegramUsername,
                maxUsername) is not null
            || user.TelegramUsername != telegramUsername
            || user.MaxUsername != maxUsername)
        {
            return false;
        }

        var avatarUrl = string.IsNullOrWhiteSpace(command.AvatarUrl)
            ? null
            : command.AvatarUrl.Trim();

        return string.Equals(user.AvatarUrl, avatarUrl, StringComparison.Ordinal);
    }

    /// <summary>
    /// Вычисляет итоговые имена пользователя после применения команды по тем же правилам,
    /// что и <see cref="User.UpdateProfile"/>: <c>null</c> — «не менять», пустая строка —
    /// снять, непустая — нормализовать.
    /// </summary>
    /// <returns>
    /// <c>false</c>, если присланное имя недопустимо: итоговое состояние тогда не определено.
    /// </returns>
    private static bool TryResolveFinalUsernames(
        User user,
        UpdateUserProfileCommand command,
        out TelegramUsername? telegramUsername,
        out MaxUsername? maxUsername)
    {
        telegramUsername = user.TelegramUsername;
        maxUsername = user.MaxUsername;

        if (command.TelegramUsername is not null)
        {
            var telegramUsernameError = TelegramUsername.Validate(
                command.TelegramUsername,
                "user.updateProfile.telegramUsername",
                nameof(command.TelegramUsername),
                out telegramUsername);
            if (telegramUsernameError is not null)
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
                out maxUsername);
            if (maxUsernameError is not null)
            {
                return false;
            }
        }

        return true;
    }
}
