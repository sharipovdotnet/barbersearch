using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.ViewModels.Admin;

/// <summary>
/// Последняя бронь клиента в админской карточке обращения.
/// </summary>
/// <remarks>
/// <para>
/// Повторяет <c>RecentBookingItem</c> веба (<c>support-customer-context.tsx</c>): услуга,
/// «мастер · салон», время в поясе салона и статус. Время берётся из
/// <c>salonTimeZoneId</c>, а не из пояса устройства: администратор должен видеть визит так
/// же, как его видел клиент.
/// </para>
/// <para>
/// Неизвестный пояс не роняет карточку: строка падает на <c>fallbackZone</c> экрана, а затем
/// на UTC — то же правило, что у слотов и записей.
/// </para>
/// </remarks>
public sealed class AdminSupportBookingItem
{
    private readonly DateTimeOffset _startAt;
    private readonly BookingStatus _status;
    private readonly string _serviceName;
    private readonly string _barberName;
    private readonly string _salonName;
    private readonly string _salonTimeZoneId;

    /// <summary>
    /// Создаёт строку из брони API.
    /// </summary>
    /// <param name="booking">Последняя бронь клиента из ответа сервера.</param>
    /// <param name="fallbackZone">
    /// Пояс на случай неизвестного <c>salonTimeZoneId</c>; <c>null</c> — UTC.
    /// </param>
    public AdminSupportBookingItem(
        AdminSupportRecentBookingResponse booking,
        TimeZoneInfo? fallbackZone = null)
    {
        ArgumentNullException.ThrowIfNull(booking);

        _startAt = booking.StartAt;
        _status = booking.Status;
        _serviceName = booking.ServiceName;
        _barberName = booking.BarberName;
        _salonName = booking.SalonName;
        _salonTimeZoneId = booking.SalonTimeZoneId;

        Id = booking.Id;
        ServiceName = booking.ServiceName;
        MetaText = AdminSupportText.BookingMeta(booking.BarberName, booking.SalonName);
        TimeText = SupportText.ShortDateTime(
            booking.StartAt,
            SalonClock.TryResolve(booking.SalonTimeZoneId)
                ?? fallbackZone
                ?? TimeZoneInfo.Utc);
        StatusText = BookingText.Status(booking.Status);
    }

    /// <summary>
    /// Идентификатор брони из ответа API.
    /// </summary>
    /// <remarks>
    /// Строка контекста поддержки только для чтения: в отличие от веба, телефон не открывает
    /// из неё карточку брони.
    /// </remarks>
    public Guid Id { get; }

    /// <summary>
    /// Название услуги из брони.
    /// </summary>
    public string ServiceName { get; }

    /// <summary>
    /// Строка «мастер · салон»: «Игорь Мастер · Салон на Тверской».
    /// </summary>
    public string MetaText { get; }

    /// <summary>
    /// Время начала визита в поясе салона: «12 дек. 12:00».
    /// </summary>
    public string TimeText { get; }

    /// <summary>
    /// Подпись статуса брони: «Подтверждена», «Отменена», «Завершена» и т. д.
    /// </summary>
    public string StatusText { get; }

    /// <summary>
    /// Совпадает ли строка с бронью API поля в поля.
    /// </summary>
    /// <remarks>
    /// Сравниваются идентификатор, начало визита, статус, названия услуги, мастера и салона и
    /// пояс салона: любое из них меняет подпись строки. Сравнение строк порядковое.
    /// </remarks>
    /// <param name="booking">Бронь из нового ответа сервера.</param>
    /// <returns><c>true</c>, если строка не изменилась.</returns>
    internal bool Matches(AdminSupportRecentBookingResponse booking) =>
        Id == booking.Id
        && _startAt == booking.StartAt
        && _status == booking.Status
        && string.Equals(_serviceName, booking.ServiceName, StringComparison.Ordinal)
        && string.Equals(_barberName, booking.BarberName, StringComparison.Ordinal)
        && string.Equals(_salonName, booking.SalonName, StringComparison.Ordinal)
        && string.Equals(_salonTimeZoneId, booking.SalonTimeZoneId, StringComparison.Ordinal);
}
