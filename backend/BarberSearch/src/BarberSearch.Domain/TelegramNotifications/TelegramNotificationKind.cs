namespace BarberSearch.Domain.TelegramNotifications;

/// <summary>
/// Вид Telegram-уведомления о брони: клиенту (виды 1–8) или мастеру (виды 9–10).
/// </summary>
/// <remarks>
/// <para>
/// Значения совпадают с <c>PushNotificationKind</c> 1–10 и уникальны вместе с видом брони и
/// временем её начала (<c>ux_telegram_notifications_booking_id</c>). Поэтому повторный тик
/// и второй экземпляр приложения не создают дублей, а перенос на новое время — новое событие.
/// </para>
/// <para>
/// Отдельное перечисление канала, а не переиспользование push-вида: у Telegram своя очередь,
/// свой транспорт и свои тексты. При этом правило перепроверки перед доставкой общее:
/// вид N (1–10) отображается в <c>PushNotificationKind</c> N, отдельных копий правил нет.
/// Решения по заявке на мастера (push 11/12) в этот срез не входят.
/// </para>
/// </remarks>
public enum TelegramNotificationKind
{
    /// <summary>
    /// Напоминание клиенту за 60 минут до подтверждённого визита.
    /// </summary>
    Reminder = 1,

    /// <summary>
    /// Клиент записался сам с поверхности, отличной от мобильного приложения.
    /// </summary>
    BookingCreatedByCustomer = 2,

    /// <summary>
    /// Мастер или администратор записал клиента вручную.
    /// </summary>
    BookingCreatedByBarber = 3,

    /// <summary>
    /// Мастер или администратор подтвердил ожидающую бронь клиента.
    /// </summary>
    BookingConfirmed = 4,

    /// <summary>
    /// Мастер или администратор отменил запись клиента.
    /// </summary>
    BookingCancelledByBarber = 5,

    /// <summary>
    /// Мастер или администратор перенёс запись клиента на другое время.
    /// </summary>
    BookingRescheduledByBarber = 6,

    /// <summary>
    /// Клиент отменил запись сам с поверхности, отличной от мобильного приложения.
    /// </summary>
    BookingCancelledByCustomer = 7,

    /// <summary>
    /// Клиент перенёс запись сам с поверхности, отличной от мобильного приложения.
    /// </summary>
    BookingRescheduledByCustomer = 8,

    /// <summary>
    /// Мастеру: клиент записался сам. Получатель — владелец профиля мастера.
    /// </summary>
    BarberBookingCreated = 9,

    /// <summary>
    /// Мастеру: запись отменена клиентом или администратором. Получатель — владелец профиля.
    /// </summary>
    BarberBookingCancelled = 10
}
