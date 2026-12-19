using BarberSearch.Domain.SupportRequests;

namespace BarberSearch.Contracts.SupportRequests.CreateSupportRequest;

/// <summary>
/// Данные запроса на создание обращения и первого сообщения.
/// </summary>
/// <remarks>
/// Владелец берётся из сессии, роль и <c>userId</c> в теле не принимаются. Обязательность и
/// формат полей проверяет домен: тема — значение <c>SupportTopic</c>, сообщение — 1..2000
/// символов после обрезки пробелов, <c>clientMessageId</c> — 1..64 символа.
/// </remarks>
/// <param name="Topic">Тема обращения.</param>
/// <param name="Message">Текст первого сообщения.</param>
/// <param name="ClientMessageId">Ключ идемпотентности первого сообщения.</param>
public record CreateSupportRequestRequest(
    SupportTopic Topic,
    string? Message,
    string? ClientMessageId);
