namespace BarberSearch.Domain.SupportRequests;

/// <summary>
/// Тема обращения в поддержку.
/// </summary>
/// <remarks>
/// Тема выбирается клиентом при создании обращения и после этого не меняется. Значения
/// явные (§10.10) и хранятся в базе именами.
/// </remarks>
public enum SupportTopic
{
    /// <summary>Вопрос по записи.</summary>
    Booking = 1,

    /// <summary>Вопрос по оплате.</summary>
    Payment = 2,

    /// <summary>Вопрос по аккаунту.</summary>
    Account = 3,

    /// <summary>Другой вопрос.</summary>
    Other = 4
}
