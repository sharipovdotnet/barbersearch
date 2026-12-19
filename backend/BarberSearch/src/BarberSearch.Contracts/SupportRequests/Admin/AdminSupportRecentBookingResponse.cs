using BarberSearch.Domain.Bookings;

namespace BarberSearch.Contracts.SupportRequests.Admin;

/// <summary>
/// Последняя бронь клиента в админской карточке обращения.
/// </summary>
/// <remarks>
/// Время приходит в UTC; показывать его нужно в поясе салона (<see cref="SalonTimeZoneId"/>),
/// а не в поясе браузера. Телефона и заметок здесь нет: карточка поддержки показывает только
/// контекст визита.
/// </remarks>
/// <param name="Id">Идентификатор брони.</param>
/// <param name="StartAt">Начало визита в UTC.</param>
/// <param name="Status">Статус брони.</param>
/// <param name="ServiceName">Название услуги.</param>
/// <param name="BarberName">Отображаемое имя мастера.</param>
/// <param name="SalonName">Название салона.</param>
/// <param name="SalonTimeZoneId">Часовой пояс салона (IANA).</param>
public record AdminSupportRecentBookingResponse(
    Guid Id,
    DateTimeOffset StartAt,
    BookingStatus Status,
    string ServiceName,
    string BarberName,
    string SalonName,
    string SalonTimeZoneId);
