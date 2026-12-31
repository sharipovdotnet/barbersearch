using BarberSearch.Application.Abstractions;
using BarberSearch.Application.BarberProfiles;
using BarberSearch.Application.Notifications;
using BarberSearch.Application.Users;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.TelegramVerifications.VerifyTelegramUsername;

/// <summary>
/// Обработчик подтверждения имени Telegram по коду из сообщения боту.
/// </summary>
/// <remarks>
/// <para>
/// Порядок шагов: идемпотентность по <c>update_id</c>, проверка формата кода, поиск владельца
/// по хешу (сначала пользователь, затем профиль барбера), доменная проверка имени и срока,
/// сохранение и ответ боту. Во всех случаях, включая неуспех, вебхук отвечает <c>200</c>:
/// Telegram ретраит не-<c>2xx</c>, а повтор не должен менять состояние.
/// </para>
/// <para>
/// Неизвестный код — не ошибка: он мог истечь, быть уже использованным или принадлежать
/// удалённому аккаунту. Неверный отправитель и истёкший срок не потребляют ожидающий код:
/// домен ничего не меняет, поэтому владелец ещё может отправить команду из нужного аккаунта,
/// пока код не заменён новым. Сбой отправки ответа не откатывает подтверждение — код
/// стабильности важнее сообщения, а ошибка попадает в журнал без имени, чата и кода.
/// </para>
/// </remarks>
public sealed class VerifyTelegramUsernameHandler : ICommandHandler<VerifyTelegramUsernameCommand>
{
    private readonly ITelegramUpdateRepository _updates;
    private readonly IUserRepository _users;
    private readonly IBarberProfileRepository _profiles;
    private readonly ITelegramSender _telegram;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<VerifyTelegramUsernameHandler> _logger;

    public VerifyTelegramUsernameHandler(
        ITelegramUpdateRepository updates,
        IUserRepository users,
        IBarberProfileRepository profiles,
        ITelegramSender telegram,
        TimeProvider timeProvider,
        ILogger<VerifyTelegramUsernameHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(telegram);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _updates = updates;
        _users = users;
        _profiles = profiles;
        _telegram = telegram;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Обрабатывает обновление бота: находит владельца кода и подтверждает имя отправителя.
    /// </summary>
    public async Task<UnitResult<Failure>> Handle(
        VerifyTelegramUsernameCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var now = _timeProvider.GetUtcNow();

        var registered = await _updates.TryRegisterAsync(command.UpdateId, now, cancellationToken);
        if (registered.IsFailure)
        {
            return registered.Error;
        }

        if (!registered.Value)
        {
            // Обновление уже обработано — вебхук всё равно ответит 200.
            return UnitResult.Success<Failure>();
        }

        if (!TelegramVerificationCode.IsVerificationCode(command.Code))
        {
            // Не код подтверждения: маршрут бота отправил сюда его по ошибке или это чужой
            // /start; подтверждать нечего, отвечать не нужно.
            return UnitResult.Success<Failure>();
        }

        var hash = TelegramVerificationCode.Hash(command.Code!);

        var userResult = await _users.FindByTelegramVerificationCodeHashAsync(
            hash,
            cancellationToken);
        if (userResult.IsFailure)
        {
            return userResult.Error;
        }

        if (userResult.Value is { } user)
        {
            var verifiedUser = user.VerifyTelegramUsername(
                command.SenderUsername ?? string.Empty,
                now);
            if (verifiedUser.IsFailure)
            {
                await SendAsync(
                    command.ChatId,
                    NotificationMessages.TELEGRAM_USERNAME_VERIFICATION_FAILED,
                    cancellationToken);

                return UnitResult.Success<Failure>();
            }

            var savedUser = await _users.UpdateAsync(user, cancellationToken);
            if (savedUser.IsFailure)
            {
                return savedUser.Error;
            }

            await SendAsync(
                command.ChatId,
                NotificationMessages.TELEGRAM_USERNAME_VERIFIED,
                cancellationToken);

            return UnitResult.Success<Failure>();
        }

        var profileResult = await _profiles.FindByTelegramVerificationCodeHashAsync(
            hash,
            cancellationToken);
        if (profileResult.IsFailure)
        {
            return profileResult.Error;
        }

        if (profileResult.Value is { } profile)
        {
            var verifiedProfile = profile.VerifyTelegramUsername(
                command.SenderUsername ?? string.Empty,
                now);
            if (verifiedProfile.IsFailure)
            {
                await SendAsync(
                    command.ChatId,
                    NotificationMessages.TELEGRAM_USERNAME_VERIFICATION_FAILED,
                    cancellationToken);

                return UnitResult.Success<Failure>();
            }

            var savedProfile = await _profiles.UpdateAsync(profile, cancellationToken);
            if (savedProfile.IsFailure)
            {
                return savedProfile.Error;
            }

            await SendAsync(
                command.ChatId,
                NotificationMessages.TELEGRAM_USERNAME_VERIFIED,
                cancellationToken);

            return UnitResult.Success<Failure>();
        }

        await SendAsync(
            command.ChatId,
            NotificationMessages.TELEGRAM_USERNAME_VERIFICATION_CODE_EXPIRED,
            cancellationToken);

        return UnitResult.Success<Failure>();
    }

    /// <summary>
    /// Отправляет ответ бота. Неудача отправки логируется без текста, имени, чата и кода:
    /// подтверждение уже сохранено, а сообщение — следствие, а не условие.
    /// </summary>
    private async Task SendAsync(
        long chatId,
        string text,
        CancellationToken cancellationToken)
    {
        var sent = await _telegram.SendMessageAsync(chatId, text, cancellationToken);
        if (sent.IsFailure)
        {
            // Коды ошибок стабильны и не содержат ни текста сообщения, ни идентификатора чата.
            _logger.LogWarning(
                "Telegram reply for a username verification update was not delivered: {Code}.",
                sent.Error.Errors.Count > 0 ? sent.Error.Errors[0].Code : "unknown");
        }
    }
}
