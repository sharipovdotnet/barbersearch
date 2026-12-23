using BarberSearch.Application.Sync;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.Me;

namespace BarberSearch.Application.UnitTests.Fakes;

/// <summary>
/// In-memory <see cref="ISyncRepository"/>: тест задаёт готовую страницу и проверяет
/// аргументы, с которыми пришёл обработчик delta-запроса.
/// </summary>
public sealed class FakeSyncRepository : ISyncRepository
{
    /// <summary>Страница броней, которую вернёт чтение.</summary>
    public SyncPage<BookingResponse> BookingPage { get; set; } = new([]);

    /// <summary>Липкий пользователь последнего чтения.</summary>
    public Guid? LastUserId { get; private set; }

    /// <summary>Курсор последнего чтения.</summary>
    public SyncCursor? LastCursor { get; private set; }

    /// <summary>Лимит последнего чтения (ожидается pageSize + 1).</summary>
    public int? LastLimit { get; private set; }

    public Task<SyncPage<BookingResponse>> GetBookingsAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        LastUserId = userId;
        LastCursor = cursor;
        LastLimit = limit;

        return Task.FromResult(BookingPage);
    }

    public Task<SyncPage<FavoriteBarberResponse>> GetFavoritesAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new SyncPage<FavoriteBarberResponse>([]));

    public Task<SyncPage<MyReviewResponse>> GetReviewsAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new SyncPage<MyReviewResponse>([]));

    public Task<SyncPage<MyProfileResponse>> GetProfileAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new SyncPage<MyProfileResponse>([]));

    public Task<SyncPage<SupportRequestDetailResponse>> GetSupportAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new SyncPage<SupportRequestDetailResponse>([]));
}
