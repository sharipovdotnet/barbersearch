namespace BarberSearch.Contracts.SupportRequests;

/// <summary>
/// Число непрочитанных сообщений поддержки для бейджа кабинета.
/// </summary>
/// <param name="UnreadCount">
/// Сообщения оператора с временем создания позже маркера прочтения клиента по всем его
/// обращениям, включая закрытые.
/// </param>
public record SupportUnreadCountResponse(int UnreadCount);
