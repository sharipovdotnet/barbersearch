using BarberSearch.Application.Bookings;
using BarberSearch.Domain.Push;
using BarberSearch.Domain.TelegramNotifications;
using CSharpFunctionalExtensions;
using Shared;
using BookingStatus = BarberSearch.Domain.Bookings.BookingStatus;

namespace BarberSearch.Application.Notifications;

/// <summary>
/// Правило перепроверки повода перед доставкой уведомления о визите — общее для push и Telegram.
/// </summary>
/// <remarks>
/// <para>
/// Доставка снова читает бронь и решает, не устарело ли сообщение. Правило зависит от вида:
/// напоминание требует <c>Confirmed</c>; событие создания доставляется, пока визит не отменён
/// и не удалён (самозапись <c>Pending</c> — нормальный случай); подтверждение требует
/// <c>Confirmed</c>; отмена — <c>Cancelled</c>; перенос — активный визит. Общие проверки:
/// бронь удалена, <c>StartAt</c> не совпадает со снимком (визит перенесли), начало наступило.
/// </para>
/// <para>
/// Одна копия правила на оба канала: Telegram-вид N (1–10) отображается в
/// <see cref="PushNotificationKind"/> N, отдельных копий нет. Решения по заявке на мастера
/// (виды 11–12) в эту политику не входят: у них свой предмет и свой обработчик.
/// </para>
/// </remarks>
public static class BookingNotificationPolicy
{
    /// <summary>
    /// Причина пропуска «визит больше не подтверждён» — для напоминания и подтверждения.
    /// </summary>
    public const string BOOKING_NOT_CONFIRMED_REASON = "booking is not confirmed";

    /// <summary>
    /// Причина пропуска «событие относится к удалённой брони».
    /// </summary>
    public const string BOOKING_DELETED_REASON = "booking was deleted";

    /// <summary>
    /// Причина пропуска «бронь отменена после создания события».
    /// </summary>
    public const string BOOKING_CANCELLED_REASON = "booking is cancelled";

    /// <summary>
    /// Причина пропуска «бронь больше не отменена».
    /// </summary>
    public const string BOOKING_NOT_CANCELLED_REASON = "booking is not cancelled";

    /// <summary>
    /// Причина пропуска «визит больше не активен» — для события переноса.
    /// </summary>
    public const string BOOKING_NOT_ACTIVE_REASON = "booking is not active";

    /// <summary>
    /// Причина пропуска «визит перенесли после создания уведомления».
    /// </summary>
    public const string RESCHEDULED_REASON = "booking was rescheduled";

    /// <summary>
    /// Причина пропуска «время визита уже наступило».
    /// </summary>
    public const string WINDOW_CLOSED_REASON = "window closed";

    /// <summary>
    /// Отображает вид Telegram-уведомления в тот же по номеру вид push.
    /// </summary>
    /// <param name="kind">Вид Telegram-уведомления (1–10).</param>
    public static PushNotificationKind ToPushKind(TelegramNotificationKind kind)
        => kind switch
        {
            TelegramNotificationKind.Reminder => PushNotificationKind.Reminder,
            TelegramNotificationKind.BookingCreatedByCustomer =>
                PushNotificationKind.BookingCreatedByCustomer,
            TelegramNotificationKind.BookingCreatedByBarber =>
                PushNotificationKind.BookingCreatedByBarber,
            TelegramNotificationKind.BookingConfirmed => PushNotificationKind.BookingConfirmed,
            TelegramNotificationKind.BookingCancelledByBarber =>
                PushNotificationKind.BookingCancelledByBarber,
            TelegramNotificationKind.BookingRescheduledByBarber =>
                PushNotificationKind.BookingRescheduledByBarber,
            TelegramNotificationKind.BookingCancelledByCustomer =>
                PushNotificationKind.BookingCancelledByCustomer,
            TelegramNotificationKind.BookingRescheduledByCustomer =>
                PushNotificationKind.BookingRescheduledByCustomer,
            TelegramNotificationKind.BarberBookingCreated =>
                PushNotificationKind.BarberBookingCreated,
            TelegramNotificationKind.BarberBookingCancelled =>
                PushNotificationKind.BarberBookingCancelled,
            _ => throw new ArgumentOutOfRangeException(
                nameof(kind),
                kind,
                "Unsupported Telegram notification kind.")
        };

    /// <summary>
    /// Относится ли Telegram-уведомление к мастеру (виды 9–10).
    /// </summary>
    /// <param name="kind">Вид Telegram-уведомления.</param>
    public static bool IsBarberKind(TelegramNotificationKind kind)
        => kind is TelegramNotificationKind.BarberBookingCreated
            or TelegramNotificationKind.BarberBookingCancelled;

    /// <summary>
    /// Проверяет повод уведомления о визите; возвращает причину пропуска или <c>null</c>.
    /// </summary>
    /// <remarks>
    /// Неизвестный вид — ошибка программы, а не повод доставить сообщение «на всякий случай»:
    /// <c>Enum.IsDefined</c> в домене и check-ограничение в базе такого не допускают,
    /// поэтому здесь исключение. Виды заявки на мастера сюда не передаются.
    /// </remarks>
    /// <param name="kind">Вид уведомления о визите (1–10).</param>
    /// <param name="bookingId">Бронь из снимка уведомления.</param>
    /// <param name="startAt">Время начала визита из снимка уведомления.</param>
    /// <param name="now">Текущий момент в UTC.</param>
    /// <param name="bookings">Репозиторий брони.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public static async Task<Result<string?, Failure>> ResolveSkipReasonAsync(
        PushNotificationKind kind,
        Guid bookingId,
        DateTimeOffset startAt,
        DateTimeOffset now,
        IBookingRepository bookings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bookings);

        var bookingResult = await bookings.GetByIdAsync(bookingId, cancellationToken);

        switch (kind)
        {
            case PushNotificationKind.Reminder:
                if (bookingResult.IsFailure
                    || bookingResult.Value.Status != BookingStatus.Confirmed)
                {
                    return Result.Success<string?, Failure>(BOOKING_NOT_CONFIRMED_REASON);
                }

                break;

            case PushNotificationKind.BookingCreatedByCustomer:
            case PushNotificationKind.BookingCreatedByBarber:
            case PushNotificationKind.BarberBookingCreated:
                if (bookingResult.IsFailure)
                {
                    return Result.Success<string?, Failure>(BOOKING_DELETED_REASON);
                }

                if (bookingResult.Value.Status == BookingStatus.Cancelled)
                {
                    return Result.Success<string?, Failure>(BOOKING_CANCELLED_REASON);
                }

                break;

            case PushNotificationKind.BookingConfirmed:
                if (bookingResult.IsFailure)
                {
                    return Result.Success<string?, Failure>(BOOKING_DELETED_REASON);
                }

                if (bookingResult.Value.Status != BookingStatus.Confirmed)
                {
                    return Result.Success<string?, Failure>(BOOKING_NOT_CONFIRMED_REASON);
                }

                break;

            case PushNotificationKind.BookingCancelledByBarber:
            case PushNotificationKind.BookingCancelledByCustomer:
            case PushNotificationKind.BarberBookingCancelled:
                if (bookingResult.IsFailure)
                {
                    return Result.Success<string?, Failure>(BOOKING_DELETED_REASON);
                }

                if (bookingResult.Value.Status != BookingStatus.Cancelled)
                {
                    return Result.Success<string?, Failure>(BOOKING_NOT_CANCELLED_REASON);
                }

                break;

            case PushNotificationKind.BookingRescheduledByBarber:
            case PushNotificationKind.BookingRescheduledByCustomer:
                if (bookingResult.IsFailure)
                {
                    return Result.Success<string?, Failure>(BOOKING_DELETED_REASON);
                }

                if (bookingResult.Value.Status
                    is BookingStatus.Cancelled
                    or BookingStatus.Completed
                    or BookingStatus.NoShow)
                {
                    return Result.Success<string?, Failure>(BOOKING_NOT_ACTIVE_REASON);
                }

                break;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(kind),
                    kind,
                    "Unsupported push notification kind.");
        }

        // Перенос и закрытое окно общие для всех видов: снимок StartAt — это повод, а не
        // текущее состояние визита. Для переноса он же отсекает устаревшее событие, когда
        // визит уже перенесли ещё раз.
        if (bookingResult.Value.StartAt != startAt)
        {
            return Result.Success<string?, Failure>(RESCHEDULED_REASON);
        }

        if (now >= startAt)
        {
            return Result.Success<string?, Failure>(WINDOW_CLOSED_REASON);
        }

        return Result.Success<string?, Failure>(null);
    }
}
