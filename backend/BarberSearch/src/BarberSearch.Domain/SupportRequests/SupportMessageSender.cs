namespace BarberSearch.Domain.SupportRequests;

/// <summary>
/// Автор сообщения поддержки: клиент или оператор.
/// </summary>
public enum SupportMessageSender
{
    /// <summary>Сообщение написал клиент — владелец обращения.</summary>
    Customer = 1,

    /// <summary>Сообщение написал оператор поддержки (администратор).</summary>
    Operator = 2
}
