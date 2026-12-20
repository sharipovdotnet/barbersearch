using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests.Admin;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests.Admin.GetAdminSupportRequests;

/// <summary>
/// Админская очередь обращений: фильтр статуса, keyset-пагинация и порядок очереди.
/// </summary>
/// <remarks>
/// <c>awaiting</c> (по умолчанию) — только <c>AwaitingSupport</c>, старые сверху
/// (<c>last_message_at ASC, id ASC</c>); <c>waiting</c>, <c>closed</c> и <c>all</c> — свежие
/// сверху (<c>last_message_at DESC, id DESC</c>). Размер страницы по умолчанию 20, диапазон
/// <c>1..100</c>; неизвестный статус — <c>400 support.request.invalidStatus</c>, чужой или
/// битый курсор — <c>400 support.cursor.invalid</c>. Доступ закрывает контроллер политикой
/// <c>AdminOnly</c>; в ответе есть email и имя клиента.
/// </remarks>
public sealed class GetAdminSupportRequestsHandler
    : IQueryHandler<PagedResponse<AdminSupportRequestSummaryResponse>, GetAdminSupportRequestsQuery>
{
    /// <summary>Размер страницы админской очереди по умолчанию.</summary>
    public const int DEFAULT_PAGE_SIZE = 20;

    private readonly ISupportRequestRepository _repository;

    public GetAdminSupportRequestsHandler(ISupportRequestRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);

        _repository = repository;
    }

    /// <inheritdoc />
    public async Task<Result<PagedResponse<AdminSupportRequestSummaryResponse>, Failure>> Handle(
        GetAdminSupportRequestsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var status = ParseStatus(query.Status);
        if (status is null)
        {
            return SupportRequestFailures.InvalidStatusFilter();
        }

        var pageSize = query.PageSize ?? DEFAULT_PAGE_SIZE;
        if (pageSize is < 1 or > Pagination.MAX_PAGE_SIZE)
        {
            return SupportRequestFailures.PageSize(Pagination.MAX_PAGE_SIZE);
        }

        var scope = status.Value.ToScope();
        SupportRequestCursor? cursor = null;
        if (!string.IsNullOrWhiteSpace(query.Cursor))
        {
            var decoded = SupportRequestCursor.Decode(query.Cursor, scope);
            if (decoded.IsFailure)
            {
                return decoded.Error;
            }

            cursor = decoded.Value;
        }

        var rowsResult = await _repository.GetAdminPageAsync(
            status.Value,
            cursor,
            pageSize + 1,
            cancellationToken);
        if (rowsResult.IsFailure)
        {
            return rowsResult.Error;
        }

        var rows = rowsResult.Value;
        var hasNextPage = rows.Count > pageSize;
        var items = hasNextPage ? rows.Take(pageSize).ToList() : rows.ToList();

        var nextCursor = hasNextPage && items.Count > 0
            ? new SupportRequestCursor(
                items[^1].LastMessageAt,
                items[^1].Id,
                scope).Encode()
            : null;

        return new PagedResponse<AdminSupportRequestSummaryResponse>(items, nextCursor);
    }

    private static AdminSupportRequestStatus? ParseStatus(string? status)
        => status?.Trim().ToLowerInvariant() switch
        {
            null or "" or "awaiting" => AdminSupportRequestStatus.Awaiting,
            "waiting" => AdminSupportRequestStatus.Waiting,
            "closed" => AdminSupportRequestStatus.Closed,
            "all" => AdminSupportRequestStatus.All,
            _ => null
        };
}
