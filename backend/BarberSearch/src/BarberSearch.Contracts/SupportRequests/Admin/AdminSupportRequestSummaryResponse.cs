using BarberSearch.Domain.SupportRequests;

namespace BarberSearch.Contracts.SupportRequests.Admin;

/// <summary>
/// Строка админской очереди обращений в поддержку.
/// </summary>
/// <remarks>
/// <see cref="HasUnread"/> — есть ли сообщения клиента позже общего маркера прочтения
/// операторов. Превью обрезано до 200 символов. Email и имя клиента допустимы только в
/// админском контракте.
/// </remarks>
/// <param name="Id">Идентификатор обращения.</param>
/// <param name="Topic">Тема обращения.</param>
/// <param name="Status">Статус обращения.</param>
/// <param name="CreatedAt">Когда обращение создано.</param>
/// <param name="LastMessageAt">Время последнего сообщения.</param>
/// <param name="HasUnread">Есть ли непрочитанные сообщения клиента.</param>
/// <param name="LastMessagePreview">Превью последнего сообщения, до 200 символов.</param>
/// <param name="LastMessageSender">Кто написал последнее сообщение.</param>
/// <param name="Customer">Клиент — владелец обращения.</param>
public record AdminSupportRequestSummaryResponse(
    Guid Id,
    SupportTopic Topic,
    SupportRequestStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastMessageAt,
    bool HasUnread,
    string LastMessagePreview,
    SupportMessageSender LastMessageSender,
    AdminSupportCustomerResponse Customer);
