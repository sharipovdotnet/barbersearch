using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.SupportRequests;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests.GetSupportRequest;

/// <summary>
/// Своё обращение (активное или закрытое) с лентой сообщений.
/// </summary>
/// <remarks>
/// Владение проверяется по <c>sub</c> сессии. Чужое обращение неотличимо от несуществующего:
/// оба дают <c>404 support.request.notFound</c>, а не <c>403</c>, чтобы не работать oracle'ом.
/// </remarks>
public sealed class GetSupportRequestHandler
    : IQueryHandler<SupportRequestDetailResponse, GetSupportRequestQuery>
{
    private readonly ISupportRequestRepository _repository;
    private readonly ICurrentUser _currentUser;

    public GetSupportRequestHandler(
        ISupportRequestRepository repository,
        ICurrentUser currentUser)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(currentUser);

        _repository = repository;
        _currentUser = currentUser;
    }

    /// <inheritdoc />
    public async Task<Result<SupportRequestDetailResponse, Failure>> Handle(
        GetSupportRequestQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var userIdResult = _currentUser.RequireUserId();
        if (userIdResult.IsFailure)
        {
            return userIdResult.Error;
        }

        var requestResult = await _repository.GetByIdAsync(query.RequestId, cancellationToken);
        if (requestResult.IsFailure)
        {
            return requestResult.Error;
        }

        var request = requestResult.Value;
        if (request.UserId != userIdResult.Value)
        {
            return SupportRequestFailures.NotFound(query.RequestId);
        }

        return SupportRequestMapper.ToDetail(request);
    }
}
