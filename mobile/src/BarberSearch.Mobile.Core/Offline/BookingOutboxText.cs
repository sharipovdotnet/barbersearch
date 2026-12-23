using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Тексты офлайн-брони для «Записей», карточки мастера и экрана конфликта.
/// </summary>
/// <remarks>
/// <para>
/// Бронь до подтверждения — не подтверждённая запись: её состояние и подписи отличаются от
/// этапа 2. Строки берутся из общего каталога, чтобы экраны не дублировали их в XAML, а
/// новые коды конфликтов объяснялись там же, где и старые.
/// </para>
/// <para>
/// Названия из старого payload могут отсутствовать: тогда показывается нейтральное «Услуга»,
/// «Салон» или «Мастер», а не сырой идентификатор. Это важно и для приватности, и для
/// читаемости карточки.
/// </para>
/// </remarks>
public static class BookingOutboxText
{
    /// <summary>
    /// Состояние брони или переноса для карточки «Записей».
    /// </summary>
    /// <param name="operation">Операция outbox.</param>
    /// <returns>
    /// «Ожидает подтверждения» для создания, «Перенос ожидает подтверждения» для переноса в
    /// ожидании, для остальных состояний — общие тексты очереди.
    /// </returns>
    public static string Status(OutboxOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        if (operation.Status is OutboxOperationStatus.Pending or OutboxOperationStatus.InFlight)
        {
            return operation.Kind switch
            {
                OutboxOperationKind.CreateBooking => Loc.T("Ожидает подтверждения"),
                OutboxOperationKind.RescheduleBooking => Loc.T("Перенос ожидает подтверждения"),
                _ => OutboxText.Status(operation),
            };
        }

        return OutboxText.Status(operation);
    }

    /// <summary>
    /// Причина конфликта брони для экрана решения.
    /// </summary>
    /// <param name="operation">Операция в конфликте.</param>
    /// <returns>Строка для человека на текущем языке интерфейса.</returns>
    public static string DescribeConflict(OutboxOperation operation) =>
        OutboxText.DescribeConflict(operation);

    /// <summary>
    /// Причина, по которой бронь не отправлена или отклонена сервером.
    /// </summary>
    /// <param name="operation">Неуспешная операция.</param>
    /// <returns>Строка для человека на текущем языке интерфейса.</returns>
    public static string DescribeFailure(OutboxOperation operation) =>
        OutboxText.DescribeFailure(operation);

    /// <summary>
    /// Текст локальной квитанции о подтверждённой брони.
    /// </summary>
    /// <param name="receipt">Квитанция.</param>
    /// <returns>Строка результата либо пустая строка для неброневых видов.</returns>
    public static string ReceiptText(OutboxReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);

        return receipt.Kind switch
        {
            OutboxOperationKind.CreateBooking => Loc.T("Запись подтверждена."),
            OutboxOperationKind.RescheduleBooking => Loc.T("Время записи перенесено."),
            _ => string.Empty,
        };
    }

    /// <summary>
    /// Имя мастера для pending-карточки с нейтральным запасным значением.
    /// </summary>
    /// <param name="payload">Payload создания брони либо <c>null</c>.</param>
    /// <returns>Публичное имя мастера или «Мастер».</returns>
    public static string BarberName(CreateBookingPayload? payload) =>
        Fallback(payload?.BarberName, "Мастер");

    /// <summary>
    /// Название услуги для pending-карточки с нейтральным запасным значением.
    /// </summary>
    /// <param name="payload">Payload создания брони либо <c>null</c>.</param>
    /// <returns>Название услуги или «Услуга».</returns>
    public static string ServiceName(CreateBookingPayload? payload) =>
        Fallback(payload?.ServiceName, "Услуга");

    /// <summary>
    /// Название салона для pending-карточки с нейтральным запасным значением.
    /// </summary>
    /// <param name="payload">Payload создания брони либо <c>null</c>.</param>
    /// <returns>Название салона или «Салон».</returns>
    public static string SalonName(CreateBookingPayload? payload) =>
        Fallback(payload?.SalonName, "Салон");

    /// <summary>
    /// Возвращает непустое название либо нейтральную строку каталога.
    /// </summary>
    private static string Fallback(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? Loc.T(fallback) : value.Trim();
}
