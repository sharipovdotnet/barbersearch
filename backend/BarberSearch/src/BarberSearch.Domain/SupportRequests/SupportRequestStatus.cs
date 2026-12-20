namespace BarberSearch.Domain.SupportRequests;

/// <summary>
/// Статус обращения в поддержку.
/// </summary>
/// <remarks>
/// <see cref="AwaitingSupport"/> — последним писал клиент, обращение ждёт ответа поддержки;
/// <see cref="AwaitingCustomer"/> — ответил оператор, ждёт клиента; <see cref="Closed"/> —
/// обращение закрыто оператором. Клиент не закрывает обращения.
/// </remarks>
public enum SupportRequestStatus
{
    /// <summary>Последним писал клиент, обращение ждёт ответа поддержки.</summary>
    AwaitingSupport = 1,

    /// <summary>Последним писал оператор, обращение ждёт клиента.</summary>
    AwaitingCustomer = 2,

    /// <summary>Обращение закрыто оператором.</summary>
    Closed = 3
}
