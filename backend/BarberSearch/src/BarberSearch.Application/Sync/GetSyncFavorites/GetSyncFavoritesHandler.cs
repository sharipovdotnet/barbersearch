using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.Sync;
using BarberSearch.Contracts.Users.Favorites;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.Sync.GetSyncFavorites;

/// <summary>
/// Обработчик delta-запроса избранного: владелец из claim'а, tombstone только при курсоре.
/// </summary>
public sealed class GetSyncFavoritesHandler
    : IQueryHandler<SyncPageResponse<FavoriteBarberResponse>, GetSyncFavoritesQuery>
{
    private readonly ISyncRepository _repository;
    private readonly ICurrentUser _currentUser;
    private readonly SyncOptions _options;
    private readonly TimeProvider _timeProvider;

    public GetSyncFavoritesHandler(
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
    /// Возвращает страницу изменений избранного пользователя.
    /// </summary>
    public Task<Result<SyncPageResponse<FavoriteBarberResponse>, Failure>> Handle(
        GetSyncFavoritesQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        return SyncQueryRunner.RunAsync(
            _currentUser,
            _options,
            _timeProvider,
            SyncResources.Favorites,
            query.Cursor,
            query.Limit,
            _repository.GetFavoritesAsync,
            cancellationToken);
    }
}
