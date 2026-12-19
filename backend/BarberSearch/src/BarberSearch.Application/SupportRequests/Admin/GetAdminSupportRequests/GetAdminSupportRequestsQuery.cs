using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests.Admin;

namespace BarberSearch.Application.SupportRequests.Admin.GetAdminSupportRequests;

/// <summary>
/// Запрос админской очереди обращений.
/// </summary>
/// <param name="Status">Фильтр <c>awaiting</c> (по умолчанию), <c>waiting</c>, <c>closed</c> или <c>all</c>.</param>
/// <param name="Cursor">Непрозрачный курсор следующей страницы.</param>
/// <param name="PageSize">Размер страницы; по умолчанию 20.</param>
public sealed record GetAdminSupportRequestsQuery(
    string? Status,
    string? Cursor,
    int? PageSize) : IQuery<PagedResponse<AdminSupportRequestSummaryResponse>>;
