using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.Bookings.RescheduleBooking;

/// <summary>
/// Команда переноса визита: меняются только начало и окончание.
/// </summary>
/// <remarks>
/// Состав полей запроса описан контрактом <c>RescheduleBookingRequest</c>; команда несёт уже
/// разобранное значение и идентификатор из маршрута. <see cref="IdempotencyKey"/> делает
/// повтор офлайн-переноса безопасным: тот же ключ и то же время — успех без записи и
/// уведомлений, тот же ключ с другим временем — конфликт. <see cref="ExpectedUpdatedAt"/>
/// защищает от применения старого переноса поверх чужого изменения. Без обоих полей
/// поведение прежнее: повтор с тем же временем — безвредный no-op (D15), а от гонок
/// защищают advisory-блокировка барбера и <c>xmin</c> брони.
/// </remarks>
/// <param name="BookingId">Идентификатор переносимой брони.</param>
/// <param name="StartAt">Новое начало визита (UTC-инстант).</param>
/// <param name="IdempotencyKey">
/// Ключ идемпотентности переноса; <c>null</c> у веба и старых клиентов.
/// </param>
/// <param name="ExpectedUpdatedAt">
/// Ожидаемая версия брони; <c>null</c> — проверка версии не выполняется.
/// </param>
public record RescheduleBookingCommand(
    Guid BookingId,
    DateTimeOffset StartAt,
    string? IdempotencyKey = null,
    DateTimeOffset? ExpectedUpdatedAt = null) : ICommand;
