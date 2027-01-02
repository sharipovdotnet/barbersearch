using BarberSearch.Application.Notifications;
using BarberSearch.Application.Push;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Notifications;
using BarberSearch.Domain.TelegramNotifications;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.TelegramNotifications;

/// <summary>
/// Общая постановка Telegram-события о брони в очередь: гейты канала и чата, снимок каталога,
/// доменная фабрика и дедуплицирующая вставка.
/// </summary>
/// <remarks>
/// <para>
/// Дешёвый путь без сети: проверка «канал включён, бот настроен, чат получателя привязан»,
/// один запрос снимка каталога и один <c>INSERT … ON CONFLICT DO NOTHING</c>. Текст собирается
/// воркером доставки (<see cref="TelegramNotificationMessages"/>).
/// </para>
/// <para>
/// Чат берётся из той таблицы, к которой относится получатель: клиентские виды 1–8 — из
/// <c>client_telegram_settings</c>, мастерские виды 9–10 — из <c>barber_notification_settings</c>
/// (её флаг <c>IsEnabled</c> про напоминания и дайджест и здесь не проверяется: событие
/// включает только привязанный чат и глобальный флаг канала). Без привязанного чата строка
/// не создаётся, поэтому «залежавшихся» событий после поздней привязки нет.
/// </para>
/// <para>
/// Выключенный канал или ненастроенный бот — успешный no-op. Гостю клиентское событие
/// отправить некуда: у брони нет получателя. Сбой снимка возвращается вызывающему, а не
/// роняет бронь; решение об обработке принимает вызывающий.
/// </para>
/// </remarks>
public sealed class TelegramNotificationEnqueuer
{
    private readonly IPushSourceRepository _source;
    private readonly ITelegramNotificationRepository _notifications;
    private readonly IClientTelegramSettingsRepository _clientSettings;
    private readonly IBarberNotificationSettingsRepository _barberSettings;
    private readonly TelegramNotificationsOptions _options;
    private readonly ITelegramBot _telegramBot;

    public TelegramNotificationEnqueuer(
        IPushSourceRepository source,
        ITelegramNotificationRepository notifications,
        IClientTelegramSettingsRepository clientSettings,
        IBarberNotificationSettingsRepository barberSettings,
        TelegramNotificationsOptions options,
        ITelegramBot telegramBot)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(clientSettings);
        ArgumentNullException.ThrowIfNull(barberSettings);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(telegramBot);

        _source = source;
        _notifications = notifications;
        _clientSettings = clientSettings;
        _barberSettings = barberSettings;
        _options = options;
        _telegramBot = telegramBot;
    }

    /// <summary>
    /// Ставит в очередь уведомление заданного вида для получателя из брони.
    /// </summary>
    /// <param name="booking">Бронь после сохранения; её <c>StartAt</c> — время события.</param>
    /// <param name="kind">Вид уведомления.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public Task<UnitResult<Failure>> EnqueueAsync(
        Booking booking,
        TelegramNotificationKind kind,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(booking);

        // Гостю отправлять некуда: у брони нет получателя.
        if (booking.UserId is not { } userId)
        {
            return Task.FromResult(UnitResult.Success<Failure>());
        }

        return EnqueueAsync(booking, kind, userId, cancellationToken);
    }

    /// <summary>
    /// Ставит в очередь уведомление заданного вида для явного получателя — клиента из брони
    /// или владельца профиля мастера.
    /// </summary>
    /// <param name="booking">Бронь после сохранения; её <c>StartAt</c> — время события.</param>
    /// <param name="kind">Вид уведомления.</param>
    /// <param name="recipientId">Пользователь-получатель.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task<UnitResult<Failure>> EnqueueAsync(
        Booking booking,
        TelegramNotificationKind kind,
        Guid recipientId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(booking);

        // Выключенный канал или ненастроенный бот не создают строк: включение — решение
        // эксплуатации, а не повод для лишних запросов на каждую бронь.
        if (!_options.Enabled || !_telegramBot.IsConfigured)
        {
            return UnitResult.Success<Failure>();
        }

        var chatLinked = await IsChatLinkedAsync(kind, recipientId, cancellationToken);
        if (chatLinked.IsFailure)
        {
            return chatLinked.Error;
        }

        if (!chatLinked.Value)
        {
            return UnitResult.Success<Failure>();
        }

        var snapshotResult = await _source.GetBookingSnapshotAsync(
            booking.BarberProfileId,
            booking.BarberServiceId,
            booking.SalonId,
            cancellationToken);
        if (snapshotResult.IsFailure)
        {
            return snapshotResult.Error;
        }

        // Историческая строка без любого звена каталога не должна мешать брони: текст
        // деградирует так же, как у push с пустым снимком.
        var snapshot = snapshotResult.Value
            ?? new PushBookingSnapshot(null, null, null, null);

        var notification = TelegramNotification.Create(
            kind,
            recipientId,
            booking.Id,
            booking.StartAt,
            snapshot.SalonName,
            snapshot.BarberName,
            snapshot.ServiceName,
            snapshot.SalonTimeZoneId);
        if (notification.IsFailure)
        {
            return notification.Error;
        }

        var added = await _notifications.TryAddAsync(notification.Value, cancellationToken);

        return added.IsFailure ? added.Error : UnitResult.Success<Failure>();
    }

    /// <summary>
    /// Привязан ли чат получателя в таблице настроек его роли.
    /// </summary>
    private async Task<Result<bool, Failure>> IsChatLinkedAsync(
        TelegramNotificationKind kind,
        Guid recipientId,
        CancellationToken cancellationToken)
    {
        if (BookingNotificationPolicy.IsBarberKind(kind))
        {
            var settings = await _barberSettings.FindByUserIdAsync(recipientId, cancellationToken);

            return settings.IsFailure
                ? Result.Failure<bool, Failure>(settings.Error)
                : Result.Success<bool, Failure>(settings.Value?.IsTelegramLinked == true);
        }

        var clientSettings = await _clientSettings.FindByUserIdAsync(recipientId, cancellationToken);

        return clientSettings.IsFailure
            ? Result.Failure<bool, Failure>(clientSettings.Error)
            : Result.Success<bool, Failure>(clientSettings.Value?.IsTelegramLinked == true);
    }
}
