using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Sync;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.Sync.GetSyncBookings;

/// <summary>
/// Обработчик delta-запроса броней: владелец из claim'а, порядок по <c>(updated_at, id)</c>.
/// </summary>
public sealed class GetSyncBookingsHandler
    : IQueryHandler<SyncPageResponse<BookingResponse>, GetSyncBookingsQuery>
{
    private readonly ISyncRepository _repository;
    private readonly ICurrentUser _currentUser;
    private readonly SyncOptions _options;
    private readonly TimeProvider _timeProvider;

    public GetSyncBookingsHandler(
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
    /// Возвращает страницу изменений броней пользователя.
    /// </summary>
    public Task<Result<SyncPageResponse<BookingResponse>, Failure>> Handle(
        GetSyncBookingsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        return SyncQueryRunner.RunAsync(
            _currentUser,
            _options,
            _timeProvider,
            SyncResources.Bookings,
            query.Cursor,
            query.Limit,
            _repository.GetBookingsAsync,
            cancellationToken);
    }
}
