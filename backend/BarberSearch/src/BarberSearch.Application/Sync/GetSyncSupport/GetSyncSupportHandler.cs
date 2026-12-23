using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.Sync;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.Sync.GetSyncSupport;

/// <summary>
/// Обработчик delta-запроса поддержки: владелец из claim'а, <c>updated_at</c> меняется
/// сообщениями, прочтением, закрытием и повторным открытием.
/// </summary>
public sealed class GetSyncSupportHandler
    : IQueryHandler<SyncPageResponse<SupportRequestDetailResponse>, GetSyncSupportQuery>
{
    private readonly ISyncRepository _repository;
    private readonly ICurrentUser _currentUser;
    private readonly SyncOptions _options;
    private readonly TimeProvider _timeProvider;

    public GetSyncSupportHandler(
        ISyncRepository repository,
        ICurrentUser currentUser,
        SyncOptions options,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _repository = repository;
        _currentUser = currentUser;
        _options = options;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Возвращает страницу обращений пользователя.
    /// </summary>
    public Task<Result<SyncPageResponse<SupportRequestDetailResponse>, Failure>> Handle(
        GetSyncSupportQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        return SyncQueryRunner.RunAsync(
            _currentUser,
            _options,
            _timeProvider,
            SyncResources.Support,
            query.Cursor,
            query.Limit,
            _repository.GetSupportAsync,
            cancellationToken);
    }
}
