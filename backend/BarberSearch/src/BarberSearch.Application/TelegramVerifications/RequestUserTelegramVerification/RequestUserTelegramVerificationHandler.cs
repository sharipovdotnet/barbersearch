using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Application.Notifications;
using BarberSearch.Application.Users;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.TelegramVerifications;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.TelegramVerifications.RequestUserTelegramVerification;

/// <summary>
/// Обработчик выдачи кода подтверждения имени Telegram пользователю из сессии.
/// </summary>
/// <remarks>
/// <para>
/// Порядок проверок зафиксирован: пользователь → имя задано → имя ещё не подтверждено →
/// бот настроен. Сначала отказ по имени, а не по боту: если подтверждать нечего, клиенту
/// нужен <c>400 user.telegramVerification.usernameRequired</c>, даже когда канал выключен.
/// </para>
/// <para>
/// Открытый код существует только в ответе; в агрегате лежит SHA-256. Повторная выдача
/// заменяет предыдущий ожидающий хеш: агрегат хранит один код. Ответ — тот же
/// <see cref="TelegramUsernameVerificationResponse"/>, что и у профиля барбера.
/// </para>
/// </remarks>
public sealed class RequestUserTelegramVerificationHandler
    : ICommandHandler<TelegramUsernameVerificationResponse, RequestUserTelegramVerificationCommand>
{
    private readonly IUserRepository _users;
    private readonly ICurrentUser _currentUser;
    private readonly ITelegramBot _telegramBot;
    private readonly TimeProvider _timeProvider;

    public RequestUserTelegramVerificationHandler(
        IUserRepository users,
        ICurrentUser currentUser,
        ITelegramBot telegramBot,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(telegramBot);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _users = users;
        _currentUser = currentUser;
        _telegramBot = telegramBot;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Проверяет состояние имени и выдаёт новый код подтверждения со ссылкой на бота.
    /// </summary>
    public async Task<Result<TelegramUsernameVerificationResponse, Failure>> Handle(
        RequestUserTelegramVerificationCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var userId = _currentUser.RequireUserId();
        if (userId.IsFailure)
        {
            return userId.Error;
        }

        var userResult = await _users.GetByIdAsync(userId.Value, cancellationToken);
        if (userResult.IsFailure)
        {
            return userResult.Error;
        }

        var user = userResult.Value;

        if (user.TelegramUsername is null)
        {
            // Код тот же, что вернул бы доменный IssueTelegramVerificationCode: проверка
            // usernameRequired стоит до alreadyVerified и bot-not-configured по порядку среза.
            return new Failure(Error.Validation(
                "user.telegramVerification.usernameRequired",
                "A Telegram username must be set before a verification code can be issued.",
                "telegramUsername"));
        }

        if (user.IsTelegramUsernameVerified)
        {
            return new Failure(Error.Conflict(
                ApiErrorCodes.User.TelegramVerificationAlreadyVerified,
                "The Telegram username is already verified."));
        }

        if (!_telegramBot.IsConfigured)
        {
            return new Failure(Error.Conflict(
                ApiErrorCodes.Notification.TelegramNotConfigured,
                "Telegram is not configured on the server."));
        }

        var now = _timeProvider.GetUtcNow();
        var code = TelegramVerificationCode.Generate();
        var expiresAt = now + TelegramVerificationLifetime.CODE_LIFETIME;

        var issued = user.IssueTelegramVerificationCode(
            TelegramVerificationCode.Hash(code),
            expiresAt,
            now);
        if (issued.IsFailure)
        {
            return issued.Error;
        }

        var saved = await _users.UpdateAsync(user, cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        return new TelegramUsernameVerificationResponse(
            code,
            _telegramBot.BuildDeepLink(code),
            expiresAt);
    }
}
