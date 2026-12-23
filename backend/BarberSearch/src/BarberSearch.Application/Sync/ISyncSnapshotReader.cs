using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Sync;
using BarberSearch.Contracts.Users.Me;

namespace BarberSearch.Application.Sync;

/// <summary>
/// Чтение актуального снимка сущности для расширения <c>current</c> конфликтного <c>409</c>.
/// </summary>
/// <remarks>
/// Владелец всегда берётся из <c>ICurrentUser</c>: параметра <c>userId</c> нет, поэтому
/// снимок не расширяет права и не открывает чужие сущности. Снимок использует те же
/// правила владения, что и операция, которая получила конфликт; чужой или несуществующий
/// идентификатор даёт <c>null</c>, и контроллер отвечает прежним <c>409</c> без <c>current</c>.
/// </remarks>
public interface ISyncSnapshotReader
{
    /// <summary>
    /// Текущая бронь пользователя, его профиля барбера или администратора; <c>null</c>,
    /// если брони нет или она чужая.
    /// </summary>
    Task<SyncSnapshotResponse<BookingResponse>?> GetBookingAsync(
        Guid bookingId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Текущее состояние своего отзыва (администратор видит любой); <c>null</c>,
    /// если отзыва нет или он чужой.
    /// </summary>
    Task<SyncSnapshotResponse<MyReviewResponse>?> GetReviewAsync(
        Guid reviewId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Профиль текущего пользователя; <c>null</c> для анонима или удалённого аккаунта.
    /// </summary>
    Task<SyncSnapshotResponse<MyProfileResponse>?> GetProfileAsync(
        CancellationToken cancellationToken = default);
}
