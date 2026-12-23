using System.Text.Json;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Mobile.Core.Api;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Локальное наложение незавершённых броней на сетку слотов.
/// </summary>
/// <remarks>
/// <para>
/// Сервер ещё не знает о слоте, который человек только что поставил в очередь, поэтому
/// сетка без наложения предложила бы его повторно. Слоты, совпадающие с любой
/// не-подтверждённой заявкой (включая <c>Failed</c> и <c>Conflict</c>), скрываются до
/// решения или подтверждения. После подтверждения сервер сам пришлёт слот занятым.
/// </para>
/// <para>
/// Методы не бросают наружу битый payload: старая или повреждённая строка просто не
/// участвует в наложении, а остальные слоты остаются доступными.
/// </para>
/// </remarks>
public static class BookingSlotOverlay
{
    /// <summary>
    /// Убирает из сетки слоты, занятые ожидающими заявками на эту же услугу и день.
    /// </summary>
    /// <param name="slots">Слоты, полученные от сервера или из кэша.</param>
    /// <param name="operations">Операции очереди текущего владельца.</param>
    /// <param name="barberProfileId">Идентификатор профиля мастера.</param>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="hairServiceId">Идентификатор услуги справочника либо <c>null</c>.</param>
    /// <param name="slotDate">Локальная дата салона.</param>
    /// <returns>Новый список без занятых заявками слотов.</returns>
    public static IReadOnlyList<BarberSlotResponse> ExcludePendingCreateSlots(
        IReadOnlyList<BarberSlotResponse> slots,
        IEnumerable<OutboxOperation> operations,
        Guid barberProfileId,
        Guid salonId,
        Guid? hairServiceId,
        DateOnly slotDate)
    {
        ArgumentNullException.ThrowIfNull(slots);
        ArgumentNullException.ThrowIfNull(operations);

        var pending = new List<CreateBookingPayload>();

        foreach (var operation in operations)
        {
            if (operation.Kind == OutboxOperationKind.CreateBooking
                && TryReadCreateBooking(operation, out var payload)
                && payload.BarberProfileId == barberProfileId
                && payload.SalonId == salonId
                && payload.HairServiceId == hairServiceId
                && payload.SlotDate == slotDate)
            {
                pending.Add(payload);
            }
        }

        if (pending.Count == 0)
        {
            return slots;
        }

        return slots
            .Where(slot => !pending.Exists(payload => payload.StartAt == slot.StartAt))
            .ToList();
    }

    /// <summary>
    /// Есть ли по брони незавершённый перенос.
    /// </summary>
    /// <param name="operations">Операции очереди текущего владельца.</param>
    /// <param name="bookingId">Идентификатор брони.</param>
    /// <returns>
    /// <c>true</c>, если есть перенос в любом неразрешённом состоянии; он запрещает второй
    /// перенос и подсказывает «Перенос ожидает подтверждения».
    /// </returns>
    public static bool HasPendingReschedule(
        IEnumerable<OutboxOperation> operations,
        Guid bookingId)
    {
        ArgumentNullException.ThrowIfNull(operations);

        return operations.Any(operation =>
            operation.Kind == OutboxOperationKind.RescheduleBooking
            && TryReadRescheduleBooking(operation, out var payload)
            && payload.BookingId == bookingId);
    }

    /// <summary>
    /// Читает payload создания брони.
    /// </summary>
    /// <param name="operation">Операция очереди.</param>
    /// <param name="payload">Payload либо значение по умолчанию при ошибке.</param>
    /// <returns><c>true</c>, если payload разобран.</returns>
    public static bool TryReadCreateBooking(
        OutboxOperation operation,
        out CreateBookingPayload payload)
    {
        ArgumentNullException.ThrowIfNull(operation);

        return TryDeserialize(operation.PayloadJson, out payload);
    }

    /// <summary>
    /// Читает payload переноса брони.
    /// </summary>
    /// <param name="operation">Операция очереди.</param>
    /// <param name="payload">Payload либо значение по умолчанию при ошибке.</param>
    /// <returns><c>true</c>, если payload разобран.</returns>
    public static bool TryReadRescheduleBooking(
        OutboxOperation operation,
        out RescheduleBookingPayload payload)
    {
        ArgumentNullException.ThrowIfNull(operation);

        return TryDeserialize(operation.PayloadJson, out payload);
    }

    /// <summary>
    /// Разбирает payload теми же настройками, что и остальные запросы API.
    /// </summary>
    private static bool TryDeserialize<T>(string payloadJson, out T payload)
        where T : class
    {
        payload = null!;

        try
        {
            var parsed = JsonSerializer.Deserialize<T>(payloadJson, ApiJson.Options);

            if (parsed is null)
            {
                return false;
            }

            payload = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
