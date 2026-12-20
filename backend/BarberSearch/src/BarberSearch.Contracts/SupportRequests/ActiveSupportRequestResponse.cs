namespace BarberSearch.Contracts.SupportRequests;

/// <summary>
/// Ответ <c>GET api/support/active</c>: активное обращение клиента или <c>null</c>.
/// </summary>
/// <param name="Request">Активное обращение с лентой либо <c>null</c>, если его нет.</param>
public record ActiveSupportRequestResponse(SupportRequestDetailResponse? Request);
