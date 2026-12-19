using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.SupportRequests;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests.GetSupportUnreadCount;

/// <summary>
/// Число непрочитанных клиентом сообщений поддержки по всем его обращениям.
/// </summary>
/// <remarks>
/// Считаются сообщения оператора с временем создания позже маркера прочтения клиента,
/// включая закрытые обращения, если ответ ещё не прочитан. Это число для бейджа кабинета;
/// оно не совпадает с <c>awaitingCount</c> сводки — там обращения в статусе
/// <c>AwaitingSupport</c>.
/// </remarks>
public sealed class GetSupportUnreadCountHandler
    : IQueryHandler<SupportUnreadCountResponse, GetSupportUnreadCountQuery>
{
    private readonly ISupportRequestRepository _repository;
    private readonly ICurrentUser _currentUser;

    public GetSupportUnreadCountHandler(
        ISupportRequestRepository repository,
        ICurrentUser currentUser)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(currentUser);

        _repository = repository;
        _currentUser = currentUser;
    }

    /// <inheritdoc />
    public async Task<Result<SupportUnreadCountResponse, Failure>> Handle(
        GetSupportUnreadCountQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var userIdResult = _currentUser.RequireUserId();
        if (userIdResult.IsFailure)
        {
            return userIdResult.Error;
        }

        var countResult = await _repository.CountUnreadForCustomerAsync(
            userIdResult.Value,
            cancellationToken);
        if (countResult.IsFailure)
        {
            return countResult.Error;
        }

        return new SupportUnreadCountResponse(countResult.Value);
    }
}
