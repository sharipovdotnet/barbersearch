using BarberSearch.Domain.SupportRequests;

namespace BarberSearch.Contracts.SupportRequests.Admin;

/// <summary>
/// Админская карточка обращения: переписка с авторами, контекст клиента и последние брони.
/// </summary>
/// <remarks>
/// Поля детали те же, что у клиентского <see cref="SupportRequestDetailResponse"/>, плюс
/// <see cref="Customer"/>, <see cref="RecentBookings"/> и автор у каждого сообщения.
/// <see cref="HasUnread"/> — для оператора: сообщения клиента позже общего маркера прочтения.
/// </remarks>
/// <param name="Id">Идентификатор обращения.</param>
/// <param name="Topic">Тема обращения.</param>
/// <param name="Status">Текущий статус.</param>
/// <param name="HasUnread">Есть ли у оператора непрочитанные сообщения клиента.</param>
/// <param name="CreatedAt">Когда обращение создано.</param>
/// <param name="LastMessageAt">Время последнего сообщения.</param>
/// <param name="ClosedAt">Когда обращение закрыто, либо <c>null</c>.</param>
/// <param name="Customer">Контекст клиента.</param>
/// <param name="RecentBookings">До трёх последних броней клиента, свежие сверху.</param>
/// <param name="Messages">Лента сообщений в порядке <c>(createdAt, id)</c> по возрастанию.</param>
public record AdminSupportRequestDetailResponse(
    Guid Id,
    SupportTopic Topic,
    SupportRequestStatus Status,
    bool HasUnread,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastMessageAt,
    DateTimeOffset? ClosedAt,
    AdminSupportCustomerDetailResponse Customer,
    IReadOnlyList<AdminSupportRecentBookingResponse> RecentBookings,
    IReadOnlyList<AdminSupportMessageResponse> Messages);
