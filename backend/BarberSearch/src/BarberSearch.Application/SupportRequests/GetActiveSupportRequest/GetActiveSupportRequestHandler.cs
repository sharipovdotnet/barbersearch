using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.SupportRequests;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests.GetActiveSupportRequest;

/// <summary>
/// Активное обращение текущего пользователя с лентой сообщений или <c>null</c>.
/// </summary>
/// <remarks>
/// Доступно любой роли: владелец берётся из <c>sub</c>, идентификатор в запросе не
/// принимается. Чтение не мутирует маркеры прочтения — это делает отдельный
/// <c>POST .../read</c>.
/// </remarks>
public sealed class GetActiveSupportRequestHandler
    : IQueryHandler<ActiveSupportRequestResponse, GetActiveSupportRequestQuery>
{
    private readonly ISupportRequestRepository _repository;
    private readonly ICurrentUser _currentUser;

    public GetActiveSupportRequestHandler(
        ISupportRequestRepository repository,
        ICurrentUser currentUser)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(currentUser);

        _repository = repository;
        _currentUser = currentUser;
    }

    /// <inheritdoc />
    public async Task<Result<ActiveSupportRequestResponse, Failure>> Handle(
        GetActiveSupportRequestQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var userIdResult = _currentUser.RequireUserId();
        if (userIdResult.IsFailure)
        {
            return userIdResult.Error;
        }

        var activeResult = await _repository.GetActiveByUserAsync(
            userIdResult.Value,
            cancellationToken);
        if (activeResult.IsFailure)
        {
            return activeResult.Error;
        }

        return new ActiveSupportRequestResponse(
            activeResult.Value is null
                ? null
                : SupportRequestMapper.ToDetail(activeResult.Value));
    }
}
