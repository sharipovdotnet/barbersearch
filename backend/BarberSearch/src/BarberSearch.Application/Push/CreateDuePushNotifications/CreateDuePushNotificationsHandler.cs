using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Notifications;
using BarberSearch.Domain.Push;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.Push.CreateDuePushNotifications;

/// <summary>
/// Обработчик тика создания push-напоминаний: за час до подтверждённого визита.
/// </summary>
/// <remarks>
/// <para>
/// Окно создания — <c>now &lt; start_at &lt;= now + ReminderLeadMinutes</c>. Ровно
/// <c>now + lead</c> попадает (это последняя минута, когда напоминание ещё полезно),
/// <c>now + lead + 1 с</c> — уже нет. Запрос в хранилище — лишь сужение выборки, поэтому
/// правило проверяется и здесь и остаётся тестируемым на фейках.
/// </para>
/// <para>
/// Бронь, созданная внутри окна, не получает «через час»: если запись на 13:50 сделана
/// в 13:40, push в 13:40 бессмысленен и только раздражает. Условие
/// <c>created_at &lt;= start_at − lead</c> есть и в SQL, и здесь — как последняя защита
/// от строки, пришедшей из источника при другом значении окна.
/// </para>
/// <para>
/// После простоя тик может впервые увидеть визит за десять минут до начала: окно ещё
/// формально открыто, но текст «Через час» — ложь. Такие строки пропускаются, если до
/// начала осталось меньше окна больше чем на два тика (и не больше пяти минут): обычный
/// тик в 60 секунд успевает, а «проснулись поздно» — нет.
/// </para>
/// <para>
/// Дедупликацию закрывает уникальный индекс по тройке <c>(booking_id, kind, start_at)</c> и
/// <c>INSERT … ON CONFLICT DO NOTHING</c>: повторный тик и второй экземпляр безопасны,
/// а <c>TryAddAsync</c> сообщает, была ли строка вставлена. Событие создания брони и события
/// статуса имеют другой <c>kind</c> и напоминанию не мешают.
/// </para>
/// </remarks>
public sealed class CreateDuePushNotificationsHandler
    : ICommandHandler<CreateDuePushNotificationsResult, CreateDuePushNotificationsCommand>
{
    private readonly IPushNotificationRepository _notifications;
    private readonly IPushSourceRepository _source;
    private readonly PushOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CreateDuePushNotificationsHandler> _logger;

    public CreateDuePushNotificationsHandler(
        IPushNotificationRepository notifications,
        IPushSourceRepository source,
        PushOptions options,
        TimeProvider timeProvider,
        ILogger<CreateDuePushNotificationsHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _notifications = notifications;
        _source = source;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Создаёт напоминания для визитов, попавших в окно на текущем тике.
    /// </summary>
    public async Task<Result<CreateDuePushNotificationsResult, Failure>> Handle(
        CreateDuePushNotificationsCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var now = _timeProvider.GetUtcNow();

        // Окно и допуск на опоздание общие с Telegram (ReminderWindow): push и Telegram
        // не должны разойтись в границах окна. После простоя тик может впервые увидеть визит,
        // до которого осталось десять минут: окно wide enough, но текст «Через час» уже ложь.
        var window = ReminderWindow.For(_options.ReminderLeadMinutes, _options.IntervalSeconds);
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
            // оформленная запись; push о ней не создаётся (см. примечание класса).
            if (window.WasCreatedInsideWindow(booking.StartAt, booking.BookingCreatedAt))
            {
                continue;
            }

            if (window.IsLate(booking.StartAt, now))
            {
                skippedLate++;

                _logger.LogDebug(
                    "Push reminder for booking {BookingId} was skipped as late: {Remaining} left.",
                    booking.BookingId,
                    booking.StartAt - now);
                continue;
            }

            var notification = PushNotification.Create(
                PushNotificationKind.Reminder,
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
                    "Push reminder for booking {BookingId} was skipped: {Code}.",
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
            // Сводку по тику пишет воркер одной строкой; здесь — подробность для Debug.
            _logger.LogDebug(
                "Push tick created {Created} notifications and skipped {SkippedLate} as late at {Now}.",
                created,
                skippedLate,
                now);
        }

        return new CreateDuePushNotificationsResult(created, skippedLate);
    }
}
