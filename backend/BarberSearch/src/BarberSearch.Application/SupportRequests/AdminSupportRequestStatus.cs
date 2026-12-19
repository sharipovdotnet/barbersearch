namespace BarberSearch.Application.SupportRequests;

/// <summary>
/// Фильтр админской очереди обращений.
/// </summary>
public enum AdminSupportRequestStatus
{
    /// <summary>Обращения в статусе <c>AwaitingSupport</c>, старые сверху (FIFO).</summary>
    Awaiting = 1,

    /// <summary>Обращения в статусе <c>AwaitingCustomer</c>, свежие сверху.</summary>
    Waiting = 2,

    /// <summary>Закрытые обращения, свежие сверху.</summary>
    Closed = 3,

    /// <summary>Все обращения, свежие сверху.</summary>
    All = 4
}
