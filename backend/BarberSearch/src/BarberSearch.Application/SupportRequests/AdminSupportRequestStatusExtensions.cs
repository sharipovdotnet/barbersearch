namespace BarberSearch.Application.SupportRequests;

/// <summary>
/// Область курсора для фильтра админской очереди.
/// </summary>
public static class AdminSupportRequestStatusExtensions
{
    /// <summary>
    /// Возвращает область курсора фильтра: курсор из одной очереди нельзя применять к другой.
    /// </summary>
    /// <param name="status">Фильтр очереди.</param>
    public static string ToScope(this AdminSupportRequestStatus status)
        => status switch
        {
            AdminSupportRequestStatus.Awaiting => SupportRequestCursor.SCOPE_AWAITING,
            AdminSupportRequestStatus.Waiting => SupportRequestCursor.SCOPE_WAITING,
            AdminSupportRequestStatus.Closed => SupportRequestCursor.SCOPE_CLOSED,
            AdminSupportRequestStatus.All => SupportRequestCursor.SCOPE_ALL,
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown support filter.")
        };
}
