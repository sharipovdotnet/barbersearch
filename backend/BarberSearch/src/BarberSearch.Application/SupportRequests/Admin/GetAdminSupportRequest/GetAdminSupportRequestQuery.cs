using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.SupportRequests.Admin;

namespace BarberSearch.Application.SupportRequests.Admin.GetAdminSupportRequest;

/// <summary>Запрос админской карточки обращения.</summary>
/// <param name="RequestId">Идентификатор обращения.</param>
public sealed record GetAdminSupportRequestQuery(Guid RequestId)
    : IQuery<AdminSupportRequestDetailResponse>;
