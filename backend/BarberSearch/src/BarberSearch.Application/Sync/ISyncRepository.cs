using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.Me;

namespace BarberSearch.Application.Sync;

/// <summary>
/// Чтение delta-страниц пользовательских ресурсов из PostgreSQL.
/// </summary>
/// <remarks>
/// Каждое чтение — keyset по <c>(at, id)</c> в порядке возрастания. Без курсора
/// возвращаются только живые строки (tombstone в полную выдачу не входят: клиенту нечего
/// удалять). С курсором живые строки и tombstone соответствующего ресурса объединяются;
/// владелец всегда приходит из <c>ICurrentUser</c> обработчика, а не из запроса.
/// <paramref name="limit"/> — это <c>pageSize + 1</c>: лишняя строка не отдаётся,
/// но взводит <c>HasMore</c>.
/// </remarks>
public interface ISyncRepository
{
    /// <summary>Все брони пользователя в любом статусе, <see cref="BookingResponse"/>.</summary>
    Task<SyncPage<BookingResponse>> GetBookingsAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>Избранное пользователя: живые строки и tombstone, <see cref="FavoriteBarberResponse"/>.</summary>
    Task<SyncPage<FavoriteBarberResponse>> GetFavoritesAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>Свои отзывы пользователя в любом статусе и tombstone, <see cref="MyReviewResponse"/>.</summary>
    Task<SyncPage<MyReviewResponse>> GetReviewsAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>Профиль пользователя — не больше одной строки, <see cref="MyProfileResponse"/>.</summary>
    Task<SyncPage<MyProfileResponse>> GetProfileAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>Обращения пользователя с лентой сообщений, <see cref="SupportRequestDetailResponse"/>.</summary>
    Task<SyncPage<SupportRequestDetailResponse>> GetSupportAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);
}
