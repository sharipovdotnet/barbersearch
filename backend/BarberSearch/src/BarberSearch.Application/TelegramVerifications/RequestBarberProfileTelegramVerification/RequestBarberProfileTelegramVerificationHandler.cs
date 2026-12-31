using BarberSearch.Application.Abstractions;
using BarberSearch.Application.BarberProfiles;
using BarberSearch.Application.Common;
using BarberSearch.Application.Notifications;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.TelegramVerifications;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.TelegramVerifications.RequestBarberProfileTelegramVerification;

/// <summary>
/// Обработчик выдачи кода подтверждения имени Telegram для профиля барбера.
/// </summary>
/// <remarks>
/// <para>
/// Сначала профиль, затем владение (<c>EnsureCanManage</c>), и только потом состояние имени.
/// Чужой профиль — <c>403 auth.forbidden</c>, несуществующий — <c>404
/// barberProfile.notFound</c>; по ответу нельзя выяснить, есть ли имя у чужого профиля.
/// </para>
/// <para>
/// Дальше порядок и коды те же, что у пользователя, с доменным префиксом профиля:
/// <c>barberProfile.telegramVerification.usernameRequired</c> — имя не задано, <c>409
/// barberProfile.telegramVerification.alreadyVerified</c> — уже подтверждено, <c>409
/// notification.telegram.notConfigured</c> — бот выключен. Хеш и срок хранятся в агрегате;
/// повторная выдача заменяет предыдущий ожидающий код.
/// </para>
/// </remarks>
public sealed class RequestBarberProfileTelegramVerificationHandler
    : ICommandHandler<TelegramUsernameVerificationResponse, RequestBarberProfileTelegramVerificationCommand>
{
    private readonly IBarberProfileRepository _profiles;
    private readonly ICurrentUser _currentUser;
    private readonly ITelegramBot _telegramBot;
    private readonly TimeProvider _timeProvider;

    public RequestBarberProfileTelegramVerificationHandler(
        IBarberProfileRepository profiles,
        ICurrentUser currentUser,
        ITelegramBot telegramBot,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(telegramBot);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _profiles = profiles;
        _currentUser = currentUser;
        _telegramBot = telegramBot;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Проверяет владение профилем и состояние имени, затем выдаёт новый код со ссылкой на бота.
    /// </summary>
    public async Task<Result<TelegramUsernameVerificationResponse, Failure>> Handle(
        RequestBarberProfileTelegramVerificationCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var profileResult = await _profiles.GetRootByIdAsync(
            command.BarberProfileId,
            cancellationToken);
        if (profileResult.IsFailure)
        {
            return profileResult.Error;
        }

        var profile = profileResult.Value;

        var allowed = _currentUser.EnsureCanManage(profile.UserId);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        if (profile.TelegramUsername is null)
        {
            // Код тот же, что вернул бы доменный IssueTelegramVerificationCode: проверка
            // usernameRequired стоит до alreadyVerified и bot-not-configured по порядку среза.
            return new Failure(Error.Validation(
                "barberProfile.telegramVerification.usernameRequired",
                "A Telegram username must be set before a verification code can be issued.",
                "telegramUsername"));
        }

        if (profile.IsTelegramUsernameVerified)
        {
            return new Failure(Error.Conflict(
                ApiErrorCodes.BarberProfile.TelegramVerificationAlreadyVerified,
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

        var issued = profile.IssueTelegramVerificationCode(
            TelegramVerificationCode.Hash(code),
            expiresAt,
            now);
        if (issued.IsFailure)
        {
            return issued.Error;
        }

        var saved = await _profiles.UpdateAsync(profile, cancellationToken);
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
