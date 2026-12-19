using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests.Admin.ReopenSupportRequest;

/// <summary>
/// Переоткрывает закрытое обращение и возвращает обновлённую карточку.
/// </summary>
/// <remarks>
/// Активное обращение — <c>409 support.request.invalidStatus</c>. Статус после переоткрытия
/// выбирается по последнему сообщению: <c>AwaitingSupport</c>, если писал клиент, иначе
/// <c>AwaitingCustomer</c>; <c>ClosedAt</c> обнуляется.
/// </remarks>
public sealed class ReopenSupportRequestHandler
    : ICommandHandler<AdminSupportRequestDetailResponse, ReopenSupportRequestCommand>
{
    private readonly ISupportRequestRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;
    private readonly AdminSupportRequestDetailBuilder _builder;

    public ReopenSupportRequestHandler(
        ISupportRequestRepository repository,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        TimeProvider timeProvider,
        AdminSupportRequestDetailBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(builder);

        _repository = repository;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
        _builder = builder;
    }

    /// <inheritdoc />
    public async Task<Result<AdminSupportRequestDetailResponse, Failure>> Handle(
        ReopenSupportRequestCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var adminIdResult = _currentUser.RequireUserId();
        if (adminIdResult.IsFailure)
        {
            return adminIdResult.Error;
        }

        var now = _timeProvider.GetUtcNow();

        var reopenedResult = await _unitOfWork.ExecuteAsync<SupportRequest>(
            async token =>
            {
                var requestResult = await _repository.GetByIdAsync(command.RequestId, token);
                if (requestResult.IsFailure)
                {
                    return requestResult.Error;
                }

                var request = requestResult.Value;
                var reopened = request.Reopen(now);
                if (reopened.IsFailure)
                {
                    return reopened.Error;
                }

                var saved = await _repository.UpdateAsync(request, token);

                return saved.IsFailure
                    ? SupportRequestFailures.MapUpdateFailure(saved.Error)
                    : request;
            },
            cancellationToken);

        if (reopenedResult.IsFailure)
        {
            return reopenedResult.Error;
        }

        return await _builder.BuildAsync(reopenedResult.Value, cancellationToken);
    }
}
