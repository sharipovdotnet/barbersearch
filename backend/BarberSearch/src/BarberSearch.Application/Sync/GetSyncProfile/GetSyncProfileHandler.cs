using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.Sync;
using BarberSearch.Contracts.Users.Me;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.Sync.GetSyncProfile;

/// <summary>
/// Обработчик delta-запроса профиля: владелец из claim'а, ответ — <see cref="MyProfileResponse"/>
/// с версией <c>UpdatedAt</c>.
/// </summary>
public sealed class GetSyncProfileHandler
    : IQueryHandler<SyncPageResponse<MyProfileResponse>, GetSyncProfileQuery>
{
    private readonly ISyncRepository _repository;
    private readonly ICurrentUser _currentUser;
    private readonly SyncOptions _options;
    private readonly TimeProvider _timeProvider;

    public GetSyncProfileHandler(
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
    /// Возвращает текущий профиль пользователя как строку delta.
    /// </summary>
    public Task<Result<SyncPageResponse<MyProfileResponse>, Failure>> Handle(
        GetSyncProfileQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        return SyncQueryRunner.RunAsync(
            _currentUser,
            _options,
            _timeProvider,
            SyncResources.Profile,
            query.Cursor,
            query.Limit,
            _repository.GetProfileAsync,
            cancellationToken);
    }
}
