using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests.Admin.CloseSupportRequest;

/// <summary>
/// Закрывает обращение оператором и возвращает обновлённую карточку.
/// </summary>
/// <remarks>
/// Уже закрытое обращение — <c>409 support.request.invalidStatus</c>; неизвестное —
/// <c>404 support.request.notFound</c>. Закрытие и чтение карточки идут в одной транзакции
/// записи; чтение контекста и броней — после коммита.
/// </remarks>
public sealed class CloseSupportRequestHandler
    : ICommandHandler<AdminSupportRequestDetailResponse, CloseSupportRequestCommand>
{
    private readonly ISupportRequestRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;
    private readonly AdminSupportRequestDetailBuilder _builder;

    public CloseSupportRequestHandler(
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
        CloseSupportRequestCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var adminIdResult = _currentUser.RequireUserId();
        if (adminIdResult.IsFailure)
        {
            return adminIdResult.Error;
        }

        var now = _timeProvider.GetUtcNow();

        var closedResult = await _unitOfWork.ExecuteAsync<SupportRequest>(
            async token =>
            {
                var requestResult = await _repository.GetByIdAsync(command.RequestId, token);
                if (requestResult.IsFailure)
                {
                    return requestResult.Error;
                }

                var request = requestResult.Value;
                var closed = request.Close(now);
                if (closed.IsFailure)
                {
                    return closed.Error;
                }

                var saved = await _repository.UpdateAsync(request, token);

                return saved.IsFailure
                    ? SupportRequestFailures.MapUpdateFailure(saved.Error)
                    : request;
            },
            cancellationToken);

        if (closedResult.IsFailure)
        {
            return closedResult.Error;
        }

        return await _builder.BuildAsync(closedResult.Value, cancellationToken);
    }
}
