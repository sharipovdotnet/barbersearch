using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Bookings;
using BarberSearch.Application.Notifications;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Notifications;
using BarberSearch.Domain.TelegramNotifications;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.TelegramNotifications.DeliverPendingTelegramNotifications;

/// <summary>
/// Обработчик тика доставки: отправляет пачку <c>Pending</c>-уведомлений в Telegram.
/// </summary>
/// <remarks>
/// <para>
/// Сначала проверяется актуальность повода общим правилом <see cref="BookingNotificationPolicy"/>
/// (то же, что у push): отменённый, перенесённый или уже начавшийся визит — <c>Skipped</c>
/// с той же причиной. Затем канал: без привязанного чата строка тоже <c>Skipped</c>
/// (<c>telegram is not linked</c>), при отвязке между постановкой и доставкой — так же.
/// </para>
/// <para>
/// Исход отправки различает два вида ошибок (<see cref="ITelegramSender"/>): «чат недоступен»
/// (<c>400</c>/<c>403</c>) даёт <c>Skipped</c> и <c>UnlinkTelegram()</c> в строке настроек
/// получателя (клиентской или барберской), чтобы не долбить мёртвый чат; всё остальное —
/// <c>MarkFailed</c> с повтором 1/5/15 минут и бюджетом попыток из настроек. На последней
/// попытке домен ставит <c>Failed</c>. <c>LastError</c> содержит только код ошибки, не текст
/// Telegram и не ПДн.
/// </para>
/// <para>
/// Текст собирается <see cref="TelegramNotificationMessages"/>: имени, телефона, заметки
/// и причины отмены в нём нет и быть не может (152-ФЗ).
/// </para>
/// </remarks>
public sealed class DeliverPendingTelegramNotificationsHandler
    : ICommandHandler<DeliverPendingTelegramNotificationsResult, DeliverPendingTelegramNotificationsCommand>
{
    /// <summary>
    /// Причина пропуска «канал не привязан».
    /// </summary>
    private const string NOT_LINKED_REASON = "telegram is not linked";

    /// <summary>
    /// Причина пропуска «Telegram отклонил чат».
    /// </summary>
    private const string CHAT_UNAVAILABLE_REASON = "telegram chat is unavailable";

    /// <summary>
    /// Задержки повторов в минутах: после первой, второй и далее неудач.
    /// </summary>
    private static readonly int[] BackoffMinutes = [1, 5, 15];

    private readonly ITelegramNotificationRepository _notifications;
    private readonly IClientTelegramSettingsRepository _clientSettings;
    private readonly IBarberNotificationSettingsRepository _barberSettings;
    private readonly IBookingRepository _bookings;
    private readonly ITelegramSender _telegram;
    private readonly TelegramNotificationsOptions _options;
    private readonly ITelegramBot _telegramBot;
    private readonly AppOptions _appOptions;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DeliverPendingTelegramNotificationsHandler> _logger;

    public DeliverPendingTelegramNotificationsHandler(
        ITelegramNotificationRepository notifications,
        IClientTelegramSettingsRepository clientSettings,
        IBarberNotificationSettingsRepository barberSettings,
        IBookingRepository bookings,
        ITelegramSender telegram,
        TelegramNotificationsOptions options,
        ITelegramBot telegramBot,
        AppOptions appOptions,
        TimeProvider timeProvider,
        ILogger<DeliverPendingTelegramNotificationsHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(clientSettings);
        ArgumentNullException.ThrowIfNull(barberSettings);
        ArgumentNullException.ThrowIfNull(bookings);
        ArgumentNullException.ThrowIfNull(telegram);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(telegramBot);
        ArgumentNullException.ThrowIfNull(appOptions);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _notifications = notifications;
        _clientSettings = clientSettings;
        _barberSettings = barberSettings;
        _bookings = bookings;
        _telegram = telegram;
        _options = options;
        _telegramBot = telegramBot;
        _appOptions = appOptions;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Отправляет очередную пачку уведомлений и возвращает счётчики для лога воркера.
    /// </summary>
    public async Task<Result<DeliverPendingTelegramNotificationsResult, Failure>> Handle(
        DeliverPendingTelegramNotificationsCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Выключенный канал или ненастроенный бот не доставляет и не меняет строки.
        if (!_options.Enabled || !_telegramBot.IsConfigured)
        {
            return new DeliverPendingTelegramNotificationsResult(0, 0, 0);
        }

        var now = _timeProvider.GetUtcNow();
        var batchSize = _options.BatchSize > 0
            ? _options.BatchSize
            : TelegramNotificationsOptions.DEFAULT_BATCH_SIZE;

        var pendingResult = await _notifications.GetPendingForDeliveryAsync(
            now,
            batchSize,
            cancellationToken);
        if (pendingResult.IsFailure)
        {
            return pendingResult.Error;
        }

        var accountUrl = NotificationMessages.AccountUrl(_appOptions.PublicUrl);
        var barberUrl = NotificationMessages.BarberUrl(_appOptions.PublicUrl);
        var sent = 0;
        var skipped = 0;
        var failed = 0;

        foreach (var notification in pendingResult.Value)
        {
            var skipReason = await BookingNotificationPolicy.ResolveSkipReasonAsync(
                BookingNotificationPolicy.ToPushKind(notification.Kind),
                notification.BookingId,
                notification.StartAt,
                now,
                _bookings,
                cancellationToken);
            if (skipReason.IsFailure)
            {
                return skipReason.Error;
            }

            if (skipReason.Value is { } reason)
            {
                var markedSkipped = await SkipAsync(notification, reason, cancellationToken);
                if (markedSkipped.IsFailure)
                {
                    return markedSkipped.Error;
                }

                skipped++;
                continue;
            }

            var isBarberKind = BookingNotificationPolicy.IsBarberKind(notification.Kind);
            var chatId = isBarberKind
                ? await FindBarberChatIdAsync(notification, cancellationToken)
                : await FindClientChatIdAsync(notification, cancellationToken);
            if (chatId.IsFailure)
            {
                return chatId.Error;
            }

            if (chatId.Value is not { } targetChatId)
            {
                var markedUnlinked = await SkipAsync(notification, NOT_LINKED_REASON, cancellationToken);
                if (markedUnlinked.IsFailure)
                {
                    return markedUnlinked.Error;
                }

                skipped++;
                continue;
            }

            var text = TelegramNotificationMessages.For(
                notification,
                now,
                accountUrl,
                barberUrl);

            var delivery = await _telegram.SendMessageAsync(targetChatId, text, cancellationToken);

            if (delivery.IsSuccess)
            {
                var markedSent = notification.MarkSent();
                if (markedSent.IsFailure)
                {
                    return markedSent.Error;
                }

                var saved = await _notifications.UpdateAsync(notification, cancellationToken);
                if (saved.IsFailure)
                {
                    return saved.Error;
                }

                sent++;
                continue;
            }

            if (IsChatUnavailable(delivery.Error))
            {
                var markedUnavailable = await SkipAsync(
                    notification,
                    CHAT_UNAVAILABLE_REASON,
                    cancellationToken);
                if (markedUnavailable.IsFailure)
                {
                    return markedUnavailable.Error;
                }

                // Мёртвый чат отвязываем в настройках получателя — клиентских или барберских,
                // в зависимости от вида: следующий тик не должен снова пытаться в него писать.
                var unlinked = await UnlinkRecipientAsync(
                    notification,
                    isBarberKind,
                    cancellationToken);
                if (unlinked.IsFailure)
                {
                    return unlinked.Error;
                }

                _logger.LogWarning(
                    "Telegram chat of user {UserId} is unavailable; notification for booking {BookingId} was skipped and the chat unlinked.",
                    notification.UserId,
                    notification.BookingId);

                skipped++;
                continue;
            }

            // Временная ошибка: попытка записывается, повтор планируется по расписанию.
            var attempt = notification.DeliveryAttempts + 1;
            var nextAttemptAt = now.AddMinutes(Backoff(attempt));

            var markedFailed = notification.MarkFailed(
                FirstErrorCode(delivery.Error),
                nextAttemptAt,
                _options.MaxAttempts);
            if (markedFailed.IsFailure)
            {
                return markedFailed.Error;
            }

            var savedFailed = await _notifications.UpdateAsync(notification, cancellationToken);
            if (savedFailed.IsFailure)
            {
                return savedFailed.Error;
            }

            failed++;
        }

        if (sent + skipped + failed > 0)
        {
            _logger.LogDebug(
                "Telegram delivery tick: sent {Sent}, skipped {Skipped}, failed {Failed}.",
                sent,
                skipped,
                failed);
        }

        return new DeliverPendingTelegramNotificationsResult(sent, skipped, failed);
    }

    /// <summary>
    /// Ищет чат клиента в <c>client_telegram_settings</c>; <c>null</c> — чат не привязан.
    /// </summary>
    private async Task<Result<long?, Failure>> FindClientChatIdAsync(
        TelegramNotification notification,
        CancellationToken cancellationToken)
    {
        var settings = await _clientSettings.FindByUserIdAsync(
            notification.UserId,
            cancellationToken);
        if (settings.IsFailure)
        {
            return settings.Error;
        }

        return settings.Value?.TelegramChatId;
    }

    /// <summary>
    /// Ищет чат мастера в <c>barber_notification_settings</c>; <c>null</c> — чат не привязан.
    /// </summary>
    private async Task<Result<long?, Failure>> FindBarberChatIdAsync(
        TelegramNotification notification,
        CancellationToken cancellationToken)
    {
        var settings = await _barberSettings.FindByUserIdAsync(
            notification.UserId,
            cancellationToken);
        if (settings.IsFailure)
        {
            return settings.Error;
        }

        return settings.Value?.TelegramChatId;
    }

    /// <summary>
    /// Отвязывает чат получателя в его таблице настроек после ошибки «чат недоступен».
    /// </summary>
    private async Task<UnitResult<Failure>> UnlinkRecipientAsync(
        TelegramNotification notification,
        bool isBarberKind,
        CancellationToken cancellationToken)
    {
        if (isBarberKind)
        {
            var settings = await _barberSettings.FindByUserIdAsync(
                notification.UserId,
                cancellationToken);
            if (settings.IsFailure)
            {
                return settings.Error;
            }

            if (settings.Value is null)
            {
                return UnitResult.Success<Failure>();
            }

            var unlinked = settings.Value.UnlinkTelegram();
            if (unlinked.IsFailure)
            {
                return unlinked.Error;
            }

            return await _barberSettings.UpdateAsync(settings.Value, cancellationToken);
        }

        var clientSettings = await _clientSettings.FindByUserIdAsync(
            notification.UserId,
            cancellationToken);
        if (clientSettings.IsFailure)
        {
            return clientSettings.Error;
        }

        if (clientSettings.Value is null)
        {
            return UnitResult.Success<Failure>();
        }

        var unlinkedClient = clientSettings.Value.UnlinkTelegram();
        if (unlinkedClient.IsFailure)
        {
            return unlinkedClient.Error;
        }

        return await _clientSettings.UpdateAsync(clientSettings.Value, cancellationToken);
    }

    /// <summary>
    /// Переводит уведомление в <c>Skipped</c> с причиной и сохраняет его.
    /// </summary>
    private async Task<UnitResult<Failure>> SkipAsync(
        TelegramNotification notification,
        string reason,
        CancellationToken cancellationToken)
    {
        var skipped = notification.MarkSkipped(reason);
        if (skipped.IsFailure)
        {
            return skipped.Error;
        }

        return await _notifications.UpdateAsync(notification, cancellationToken);
    }

    /// <summary>
    /// Задержка следующей попытки в минутах: 1, затем 5, затем 15.
    /// </summary>
    private static int Backoff(int attempt)
    {
        var index = Math.Clamp(attempt - 1, 0, BackoffMinutes.Length - 1);

        return BackoffMinutes[index];
    }

    /// <summary>
    /// Отличает «чат недоступен» (повторять нельзя) от временной ошибки отправки.
    /// </summary>
    private static bool IsChatUnavailable(Failure failure)
        => failure.Errors.Any(error =>
            error.Code == ApiErrorCodes.Notification.TelegramChatUnavailable);

    /// <summary>
    /// Код первой ошибки отправки — стабильная диагностика для <c>LastError</c>, а не текст
    /// внешнего сервиса.
    /// </summary>
    private static string? FirstErrorCode(Failure failure)
        => failure.Errors.Count > 0 ? failure.Errors[0].Code : null;
}
