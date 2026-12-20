using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests.MarkSupportRequestRead;

/// <summary>
/// Отмечает своё обращение прочитанным клиентом.
/// </summary>
/// <remarks>
/// Маркер <c>CustomerLastReadAt</c> сдвигается в текущий момент; статус не меняется, закрытое
/// обращение тоже можно читать. Чужое — <c>404 support.request.notFound</c>. Проигранный
/// <c>xmin</c> — <c>409 support.request.conflict</c>.
/// </remarks>
public sealed class MarkSupportRequestReadHandler
    : ICommandHandler<MarkSupportRequestReadCommand>
{
    private readonly ISupportRequestRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;

    public MarkSupportRequestReadHandler(
        ISupportRequestRepository repository,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _repository = repository;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public async Task<UnitResult<Failure>> Handle(
        MarkSupportRequestReadCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var userIdResult = _currentUser.RequireUserId();
        if (userIdResult.IsFailure)
        {
            return UnitResult.Failure(userIdResult.Error);
        }

        var userId = userIdResult.Value;
        var now = _timeProvider.GetUtcNow();

        return await _unitOfWork.ExecuteAsync(
            async token =>
            {
                var requestResult = await _repository.GetByIdAsync(command.RequestId, token);
                if (requestResult.IsFailure)
                {
                    return UnitResult.Failure(requestResult.Error);
                }

                var request = requestResult.Value;
                if (request.UserId != userId)
                {
                    return UnitResult.Failure(
                        SupportRequestFailures.NotFound(command.RequestId));
                }

                var marked = request.MarkReadByCustomer(now);
                if (marked.IsFailure)
                {
                    return marked;
                }

                var saved = await _repository.UpdateAsync(request, token);

                return saved.IsFailure
                    ? UnitResult.Failure(SupportRequestFailures.MapUpdateFailure(saved.Error))
                    : UnitResult.Success<Failure>();
            },
            cancellationToken);
    }
}
