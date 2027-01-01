using BarberSearch.Application.Abstractions;
using BarberSearch.Application.TelegramNotifications;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.Notifications.LinkTelegramChat;

/// <summary>
/// Обработчик привязки барберского чата Telegram по одноразовому коду.
/// </summary>
/// <remarks>
/// <para>
/// Порядок шагов: идемпотентность по <c>update_id</c>, транзакция с advisory-блокировкой
/// чата, поиск настроек по хешу и сроку кода, проверка «чат уже привязан к другому
/// пользователю» по обеим таблицам, затем <c>LinkTelegram</c> и сохранение. Во всех случаях,
/// включая неуспех, бот отвечает сообщением, а вебхук отвечает <c>200</c>: Telegram ретраит
/// не-<c>2xx</c>, и повтор не должен менять состояние.
/// </para>
/// <para>
/// Проверка владения чатом общая с клиентской привязкой
/// (<see cref="ITelegramChatOwnership"/>): один чат — один пользователь сайта, а свой чат
/// в другой роли тому же пользователю разрешён. Неизвестный или истёкший код — не ошибка
/// (код одноразовый и живёт 10 минут), а повод отправить «Код устарел…».
/// </para>
/// <para>
/// Ответ бота отправляется после коммита: отправка не влияет на успех привязки, и если
/// Telegram недоступен, чат всё равно остаётся привязанным, а ошибка логируется стабильным
/// кодом без текста и чата.
/// </para>
/// </remarks>
public sealed class LinkTelegramChatHandler : ICommandHandler<LinkTelegramChatCommand>
{
    private enum LinkOutcome
    {
        Linked,
        Expired,
        Busy
    }

    private readonly ITelegramUpdateRepository _updates;
    private readonly IBarberNotificationSettingsRepository _settings;
    private readonly ITelegramChatOwnership _ownership;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITelegramSender _telegram;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<LinkTelegramChatHandler> _logger;

    public LinkTelegramChatHandler(
        ITelegramUpdateRepository updates,
        IBarberNotificationSettingsRepository settings,
        ITelegramChatOwnership ownership,
        IUnitOfWork unitOfWork,
        ITelegramSender telegram,
        TimeProvider timeProvider,
        ILogger<LinkTelegramChatHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(ownership);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(telegram);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _updates = updates;
        _settings = settings;
        _ownership = ownership;
        _unitOfWork = unitOfWork;
        _telegram = telegram;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Обрабатывает обновление бота: регистрирует его, находит код и привязывает чат.
    /// </summary>
    public async Task<UnitResult<Failure>> Handle(
        LinkTelegramChatCommand command,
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

        if (string.IsNullOrWhiteSpace(command.Code))
        {
            // Бот получил не /start: привязывать нечего, отвечать не нужно.
            return UnitResult.Success<Failure>();
        }

        var hash = TelegramLinkCode.Hash(command.Code);

        var outcome = await _unitOfWork.ExecuteAsync<LinkOutcome>(async ct =>
        {
            var locked = await _ownership.AcquireChatLockAsync(command.ChatId, ct);
            if (locked.IsFailure)
            {
                return locked.Error;
            }

            var settingsResult = await _settings.FindByTelegramLinkCodeHashAsync(
                hash,
                now,
                ct);
            if (settingsResult.IsFailure)
            {
                return settingsResult.Error;
            }

            var settings = settingsResult.Value;

            if (settings is null)
            {
                return LinkOutcome.Expired;
            }

            var linkedToAnother = await _ownership.IsChatLinkedToAnotherUserAsync(
                command.ChatId,
                settings.UserId,
                ct);
            if (linkedToAnother.IsFailure)
            {
                return linkedToAnother.Error;
            }

            if (linkedToAnother.Value)
            {
                return LinkOutcome.Busy;
            }

            var linked = settings.LinkTelegram(command.ChatId, now);
            if (linked.IsFailure)
            {
                return linked.Error;
            }

            var saved = await _settings.UpdateAsync(settings, ct);
            if (saved.IsFailure)
            {
                return saved.Error;
            }

            return LinkOutcome.Linked;
        }, cancellationToken);

        if (outcome.IsFailure)
        {
            return outcome.Error;
        }

        await SendAsync(command.ChatId, ReplyFor(outcome.Value), cancellationToken);

        return UnitResult.Success<Failure>();
    }

    /// <summary>
    /// Текст ответа бота по исходу привязки.
    /// </summary>
    private static string ReplyFor(LinkOutcome outcome)
        => outcome switch
        {
            LinkOutcome.Linked => NotificationMessages.TELEGRAM_LINKED,
            LinkOutcome.Busy => NotificationMessages.TELEGRAM_CHAT_ALREADY_LINKED,
            _ => NotificationMessages.TELEGRAM_LINK_CODE_EXPIRED
        };

    /// <summary>
    /// Отправляет ответ бота. Неудача отправки логируется без текста и чата: привязка уже
    /// выполнена, а сообщение — следствие, а не условие.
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
                "Telegram reply for a chat link update was not delivered: {Code}.",
                sent.Error.Errors.Count > 0 ? sent.Error.Errors[0].Code : "unknown");
        }
    }
}
