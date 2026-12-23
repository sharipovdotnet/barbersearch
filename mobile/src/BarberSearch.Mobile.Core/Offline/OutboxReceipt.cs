namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Локальная квитанция о подтверждённой брони.
/// </summary>
/// <remarks>
/// <para>
/// Квитанция пишется в той же транзакции, что и удаление строки outbox: успешная бронь не
/// может исчезнуть из очереди без следа для человека. Она принадлежит владельцу, видна
/// только ему и переживает <c>401</c>; явный выход удаляет её вместе с очередью.
/// </para>
/// <para>
/// <paramref name="SeenAt"/> равен <c>null</c>, пока результат ещё не показан. После показа
/// экран отмечает квитанцию прочитанной, и она живёт до очистки по сроку.
/// </para>
/// </remarks>
/// <param name="OperationId">Идентификатор операции outbox, породившей квитанцию.</param>
/// <param name="Kind">Вид операции: создание или перенос брони.</param>
/// <param name="EntityKey">Ключ сущности строки outbox на момент подтверждения.</param>
/// <param name="BookingId">
/// Идентификатор подтверждённой брони: для создания — из ответа сервера, для переноса — из
/// payload строки.
/// </param>
/// <param name="CompletedAt">Момент подтверждения операции.</param>
/// <param name="SeenAt">Момент показа результата человеку либо <c>null</c>.</param>
public sealed record OutboxReceipt(
    Guid OperationId,
    OutboxOperationKind Kind,
    string EntityKey,
    Guid? BookingId,
    DateTimeOffset CompletedAt,
    DateTimeOffset? SeenAt);
