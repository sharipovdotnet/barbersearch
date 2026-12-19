using BarberSearch.Domain.SupportRequests;

namespace BarberSearch.Contracts.SupportRequests;

/// <summary>
/// Строка истории обращений клиента.
/// </summary>
/// <remarks>
/// <see cref="LastMessagePreview"/> — последнее сообщение, обрезанное до 200 символов.
/// <c>hasUnread</c> здесь намеренно нет: история закрытых не меняется, а непрочитанные
/// считает отдельный <c>GET api/support/unread-count</c>.
/// </remarks>
/// <param name="Id">Идентификатор обращения.</param>
/// <param name="Topic">Тема обращения.</param>
/// <param name="Status">Статус обращения.</param>
/// <param name="CreatedAt">Когда обращение создано.</param>
/// <param name="LastMessageAt">Время последнего сообщения.</param>
/// <param name="ClosedAt">Когда обращение закрыто, либо <c>null</c>.</param>
/// <param name="LastMessagePreview">Превью последнего сообщения, до 200 символов.</param>
/// <param name="LastMessageSender">Кто написал последнее сообщение.</param>
public record SupportRequestSummaryResponse(
    Guid Id,
    SupportTopic Topic,
    SupportRequestStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastMessageAt,
    DateTimeOffset? ClosedAt,
    string LastMessagePreview,
    SupportMessageSender LastMessageSender);
