using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Notifications;
using BarberSearch.Application.Push;
using BarberSearch.Domain.TelegramNotifications;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.TelegramNotifications.CreateDueTelegramNotifications;

/// <summary>
/// Обработчик тика создания Telegram-напоминаний клиентам: за 60 минут до визита.
/// </summary>
/// <remarks>
/// <para>
/// Правило окна общее с push и живёт в <see cref="ReminderWindow"/>: подтверждённая бронь
/// зарегистрированного клиента в окне <c>(now, now + 60 минут]</c>, созданная не позже
/// <c>start_at − 60 минут</c>; опоздание тика — не больше двух интервалов (и не больше
/// пяти минут). Обработчик повторяет правило в коде, поэтому границы проверяются и на фейках.
/// </para>
/// <para>
/// Строка создаётся только при включённом канале, настроенном боте и привязанном клиентском
/// чате: «залежавшихся» событий после поздней привязки нет. Дедупликацию закрывает
/// уникальный индекс по тройке <c>(booking_id, kind, start_at)</c> и
/// <c>INSERT … ON CONFLICT DO NOTHING</c>.
/// </para>
/// </remarks>
public sealed class CreateDueTelegramNotificationsHandler
    : ICommandHandler<CreateDueTelegramNotificationsResult, CreateDueTelegramNotificationsCommand>
{
    private readonly ITelegramNotificationRepository _notifications;
    private readonly IClientTelegramSettingsRepository _clientSettings;
    private readonly IPushSourceRepository _source;
    private readonly TelegramNotificationsOptions _options;
    private readonly ITelegramBot _telegramBot;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CreateDueTelegramNotificationsHandler> _logger;

    public CreateDueTelegramNotificationsHandler(
        ITelegramNotificationRepository notifications,
        IClientTelegramSettingsRepository clientSettings,
        IPushSourceRepository source,
        TelegramNotificationsOptions options,
        ITelegramBot telegramBot,
        TimeProvider timeProvider,
        ILogger<CreateDueTelegramNotificationsHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(clientSettings);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(telegramBot);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _notifications = notifications;
        _clientSettings = clientSettings;
        _source = source;
        _options = options;
        _telegramBot = telegramBot;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Создаёт напоминания для визитов, попавших в окно на текущем тике.
    /// </summary>
    public async Task<Result<CreateDueTelegramNotificationsResult, Failure>> Handle(
        CreateDueTelegramNotificationsCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Выключенный канал или ненастроенный бот — no-op: строки не создаются.
        if (!_options.Enabled || !_telegramBot.IsConfigured)
        {
            return new CreateDueTelegramNotificationsResult(0, 0);
        }

        var now = _timeProvider.GetUtcNow();
        var window = ReminderWindow.For(
            TelegramNotificationsOptions.REMINDER_LEAD_MINUTES,
            _options.IntervalSeconds);
        var windowEnd = window.EndFor(now);

        var bookingsResult = await _source.GetDueBookingsAsync(
            now,
            windowEnd,
            window.LeadMinutes,
            cancellationToken);
        if (bookingsResult.IsFailure)
        {
            return bookingsResult.Error;
        }

        var created = 0;
        var skippedLate = 0;

        foreach (var booking in bookingsResult.Value)
        {
            if (!window.Contains(booking.StartAt, now))
            {
                continue;
            }

            // Бронь, созданная внутри окна напоминания, — не «через час», а только что
            // оформленная запись; напоминание о ней не создаётся.
            if (window.WasCreatedInsideWindow(booking.StartAt, booking.BookingCreatedAt))
            {
                continue;
            }

            if (window.IsLate(booking.StartAt, now))
            {
                skippedLate++;

                _logger.LogDebug(
                    "Telegram reminder for booking {BookingId} was skipped as late: {Remaining} left.",
                    booking.BookingId,
                    booking.StartAt - now);
                continue;
            }

            var settingsResult = await _clientSettings.FindByUserIdAsync(
                booking.UserId,
                cancellationToken);
            if (settingsResult.IsFailure)
            {
                return settingsResult.Error;
            }

            if (settingsResult.Value is null || !settingsResult.Value.IsTelegramLinked)
            {
                // Нет привязанного клиентского чата — напоминание не создаётся.
                continue;
            }

            var notification = TelegramNotification.Create(
                TelegramNotificationKind.Reminder,
                booking.UserId,
                booking.BookingId,
                booking.StartAt,
                booking.SalonName,
                booking.BarberName,
                booking.ServiceName,
                booking.SalonTimeZoneId);
            if (notification.IsFailure)
            {
                _logger.LogWarning(
                    "Telegram reminder for booking {BookingId} was skipped: {Code}.",
                    booking.BookingId,
                    notification.Error.Errors[0].Code);
                continue;
            }

            var added = await _notifications.TryAddAsync(notification.Value, cancellationToken);
            if (added.IsFailure)
            {
                return added.Error;
            }

            if (added.Value)
            {
                created++;
            }
        }

        if (created > 0 || skippedLate > 0)
        {
            _logger.LogDebug(
                "Telegram tick created {Created} reminders and skipped {SkippedLate} as late at {Now}.",
                created,
                skippedLate,
                now);
        }

        return new CreateDueTelegramNotificationsResult(created, skippedLate);
    }
}
