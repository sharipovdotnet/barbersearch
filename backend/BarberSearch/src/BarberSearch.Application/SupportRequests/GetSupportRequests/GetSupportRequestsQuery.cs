using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;

namespace BarberSearch.Application.SupportRequests.GetSupportRequests;

/// <summary>
/// Запрос истории закрытых обращений текущего пользователя.
/// </summary>
/// <param name="Cursor">Непрозрачный курсор следующей страницы.</param>
/// <param name="PageSize">Размер страницы; по умолчанию 10.</param>
public sealed record GetSupportRequestsQuery(string? Cursor, int? PageSize)
    : IQuery<PagedResponse<SupportRequestSummaryResponse>>;
