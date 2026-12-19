using BarberSearch.Domain.SupportRequests;

namespace BarberSearch.Contracts.SupportRequests;

/// <summary>
/// Обращение в поддержку с полной лентой сообщений — ответ клиенту.
/// </summary>
/// <remarks>
/// Клиентский контракт не содержит <c>userId</c>, email, имени и идентификатора оператора:
/// автор поддержки для клиента всегда «Поддержка». Время — UTC.
/// </remarks>
/// <param name="Id">Идентификатор обращения.</param>
/// <param name="Topic">Тема обращения.</param>
/// <param name="Status">Текущий статус.</param>
/// <param name="HasUnread">Есть ли у клиента непрочитанные сообщения поддержки.</param>
/// <param name="CreatedAt">Когда обращение создано.</param>
/// <param name="LastMessageAt">Время последнего сообщения.</param>
/// <param name="ClosedAt">Когда обращение закрыто, либо <c>null</c>.</param>
/// <param name="Messages">Лента сообщений в порядке <c>(createdAt, id)</c> по возрастанию.</param>
public record SupportRequestDetailResponse(
    Guid Id,
    SupportTopic Topic,
    SupportRequestStatus Status,
    bool HasUnread,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastMessageAt,
    DateTimeOffset? ClosedAt,
    IReadOnlyList<SupportMessageResponse> Messages);
