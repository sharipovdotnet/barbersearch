using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.SupportRequests;

namespace BarberSearch.Application.SupportRequests.GetActiveSupportRequest;

/// <summary>
/// Запрос активного обращения текущего пользователя.
/// </summary>
public sealed record GetActiveSupportRequestQuery : IQuery<ActiveSupportRequestResponse>;
