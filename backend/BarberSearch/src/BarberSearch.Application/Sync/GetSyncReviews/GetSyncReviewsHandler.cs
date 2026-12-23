using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Sync;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.Sync.GetSyncReviews;

/// <summary>
/// Обработчик delta-запроса отзывов: владелец из claim'а, tombstone только при курсоре.
/// </summary>
public sealed class GetSyncReviewsHandler
    : IQueryHandler<SyncPageResponse<MyReviewResponse>, GetSyncReviewsQuery>
{
    private readonly ISyncRepository _repository;
    private readonly ICurrentUser _currentUser;
    private readonly SyncOptions _options;

    public GetSyncReviewsHandler(
        ISyncRepository repository,
        ICurrentUser currentUser,
        SyncOptions options)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(options);

        _repository = repository;
        _currentUser = currentUser;
        _options = options;
    }

    /// <summary>
    /// Возвращает страницу изменений отзывов пользователя.
    /// </summary>
    public Task<Result<SyncPageResponse<MyReviewResponse>, Failure>> Handle(
        GetSyncReviewsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        return SyncQueryRunner.RunAsync(
            _currentUser,
            _options,
            SyncResources.Reviews,
            query.Cursor,
            query.Limit,
            _repository.GetReviewsAsync,
            cancellationToken);
    }
}
