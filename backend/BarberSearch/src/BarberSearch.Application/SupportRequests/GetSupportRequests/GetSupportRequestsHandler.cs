using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests.GetSupportRequests;

/// <summary>
/// История закрытых обращений текущего пользователя, свежие сверху.
/// </summary>
/// <remarks>
/// Только закрытые обращения: активное читается через <c>GET api/support/active</c>.
/// Порядок <c>last_message_at DESC, id DESC</c>, keyset-курсор принадлежит области
/// <c>client</c>; курсор другой очереди — <c>400 support.cursor.invalid</c>. Размер страницы
/// по умолчанию 10, диапазон <c>1..100</c> (<c>400 support.pageSize</c>).
/// </remarks>
public sealed class GetSupportRequestsHandler
    : IQueryHandler<PagedResponse<SupportRequestSummaryResponse>, GetSupportRequestsQuery>
{
    /// <summary>Размер страницы истории по умолчанию.</summary>
    public const int DEFAULT_PAGE_SIZE = 10;

    private readonly ISupportRequestRepository _repository;
    private readonly ICurrentUser _currentUser;

    public GetSupportRequestsHandler(
        ISupportRequestRepository repository,
        ICurrentUser currentUser)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(currentUser);

        _repository = repository;
        _currentUser = currentUser;
    }

    /// <inheritdoc />
    public async Task<Result<PagedResponse<SupportRequestSummaryResponse>, Failure>> Handle(
        GetSupportRequestsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var userIdResult = _currentUser.RequireUserId();
        if (userIdResult.IsFailure)
        {
            return userIdResult.Error;
        }

        var pageSize = query.PageSize ?? DEFAULT_PAGE_SIZE;
        if (pageSize is < 1 or > Pagination.MAX_PAGE_SIZE)
        {
            return SupportRequestFailures.PageSize(Pagination.MAX_PAGE_SIZE);
        }

        SupportRequestCursor? cursor = null;
        if (!string.IsNullOrWhiteSpace(query.Cursor))
        {
            var decoded = SupportRequestCursor.Decode(
                query.Cursor,
                SupportRequestCursor.SCOPE_CLIENT);
            if (decoded.IsFailure)
            {
                return decoded.Error;
            }

            cursor = decoded.Value;
        }

        var rowsResult = await _repository.GetClientPageAsync(
            userIdResult.Value,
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
                SupportRequestCursor.SCOPE_CLIENT).Encode()
            : null;

        return new PagedResponse<SupportRequestSummaryResponse>(items, nextCursor);
    }
}
