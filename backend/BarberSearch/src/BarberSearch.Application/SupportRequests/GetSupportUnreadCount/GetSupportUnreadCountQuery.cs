using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.SupportRequests;

namespace BarberSearch.Application.SupportRequests.GetSupportUnreadCount;

/// <summary>Запрос числа непрочитанных сообщений поддержки текущего пользователя.</summary>
public sealed record GetSupportUnreadCountQuery : IQuery<SupportUnreadCountResponse>;
