using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.SupportRequests;

namespace BarberSearch.Application.SupportRequests.GetSupportRequest;

/// <summary>Запрос своего обращения по идентификатору.</summary>
/// <param name="RequestId">Идентификатор обращения.</param>
public sealed record GetSupportRequestQuery(Guid RequestId)
    : IQuery<SupportRequestDetailResponse>;
