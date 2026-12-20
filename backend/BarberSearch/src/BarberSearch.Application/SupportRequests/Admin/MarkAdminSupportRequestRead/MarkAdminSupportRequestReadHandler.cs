using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests.Admin.MarkAdminSupportRequestRead;

/// <summary>
/// Отмечает обращение прочитанным оператором.
/// </summary>
/// <remarks>
/// Маркер <c>OperatorLastReadAt</c> общий для всех администраторов: прочтение одним снимает
/// точку непрочитанного у всех (осознанное упрощение MVP). Статус не меняется, закрытое
/// обращение тоже можно читать. Неизвестное — <c>404 support.request.notFound</c>.
/// </remarks>
public sealed class MarkAdminSupportRequestReadHandler
    : ICommandHandler<MarkAdminSupportRequestReadCommand>
{
    private readonly ISupportRequestRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;

    public MarkAdminSupportRequestReadHandler(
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
        MarkAdminSupportRequestReadCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var adminIdResult = _currentUser.RequireUserId();
        if (adminIdResult.IsFailure)
        {
            return UnitResult.Failure(adminIdResult.Error);
        }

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
                var marked = request.MarkReadByOperator(now);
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
