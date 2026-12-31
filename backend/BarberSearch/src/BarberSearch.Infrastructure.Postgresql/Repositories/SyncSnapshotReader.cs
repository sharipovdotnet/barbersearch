using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Application.Sync;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Sync;
using BarberSearch.Contracts.Users.Me;
using Microsoft.EntityFrameworkCore;

namespace BarberSearch.Infrastructure.Postgresql.Repositories;

/// <summary>
/// Чтение текущего снимка сущности для расширения <c>current</c> конфликтного <c>409</c>.
/// </summary>
/// <remarks>
/// Владелец берётся из <see cref="ICurrentUser"/>; чужая или несуществующая сущность даёт
/// <c>null</c>. Для брони действуют те же правила доступа, что у отмены: владелец, барбер
/// профиля или администратор; для отзыва — автор или администратор; профиль — только свой.
/// </remarks>
public sealed class SyncSnapshotReader : ISyncSnapshotReader
{
    private readonly ApplicationDbContext _context;
    private readonly ICurrentUser _currentUser;

    public SyncSnapshotReader(ApplicationDbContext context, ICurrentUser currentUser)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(currentUser);

        _context = context;
        _currentUser = currentUser;
    }

    /// <inheritdoc />
    public async Task<SyncSnapshotResponse<BookingResponse>?> GetBookingAsync(
        Guid bookingId,
        CancellationToken cancellationToken = default)
    {
        var userIdResult = _currentUser.RequireUserId();
        if (userIdResult.IsFailure)
        {
            return null;
        }

        var userId = userIdResult.Value;

        var booking = await _context.Bookings
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == bookingId, cancellationToken);

        if (booking is null)
        {
            return null;
        }

        if (booking.UserId != userId && !_currentUser.IsAdmin)
        {
            var isBarber = await _context.BarberProfiles
                .AsNoTracking()
                .AnyAsync(
                    profile => profile.Id == booking.BarberProfileId && profile.UserId == userId,
                    cancellationToken);

            if (!isBarber)
            {
                return null;
            }
        }

        var hasReview = await _context.Reviews
            .AsNoTracking()
            .AnyAsync(review => review.BookingId == bookingId, cancellationToken);

        var phone = await _context.BarberProfiles
            .AsNoTracking()
            .Where(profile => profile.Id == booking.BarberProfileId)
            .Select(profile => profile.PhoneNumber == null ? null : profile.PhoneNumber.Value)
            .FirstOrDefaultAsync(cancellationToken);

        var response = new BookingResponse(
            booking.Id,
            booking.UserId,
            booking.BarberProfileId,
            booking.BarberServiceId,
            booking.SalonId,
            booking.StartAt,
            booking.EndAt,
            booking.Price,
            booking.Status,
            booking.IdempotencyKey,
            booking.CustomerNote,
            booking.BarberNote,
            booking.CancellationReason,
            booking.CreatedAt,
            hasReview,
            phone,
            booking.UpdatedAt);

        return new SyncSnapshotResponse<BookingResponse>(
            SyncResources.Bookings,
            booking.Id,
            booking.UpdatedAt,
            response);
    }

    /// <inheritdoc />
    public async Task<SyncSnapshotResponse<MyReviewResponse>?> GetReviewAsync(
        Guid reviewId,
        CancellationToken cancellationToken = default)
    {
        var userIdResult = _currentUser.RequireUserId();
        if (userIdResult.IsFailure)
        {
            return null;
        }

        var owner = await _context.Reviews
            .AsNoTracking()
            .Where(review => review.Id == reviewId)
            .Select(review => new { review.UserId })
            .SingleOrDefaultAsync(cancellationToken);

        if (owner is null)
        {
            return null;
        }

        if (owner.UserId != userIdResult.Value && !_currentUser.IsAdmin)
        {
            return null;
        }

        // Контекст визита собирается существующей проекцией «мои отзывы», без предела:
        // строка ищется по id до соединений и не читает остальные отзывы автора.
        var row = await ReviewRepository.BuildMyReviewsQuery(
                _context,
                owner.UserId,
                reviewId: reviewId)
            .SingleOrDefaultAsync(cancellationToken);

        if (row is null)
        {
            return null;
        }

        var response = ReviewRepository.ToMyResponse(row);

        return new SyncSnapshotResponse<MyReviewResponse>(
            SyncResources.Reviews,
            reviewId,
            response.UpdatedAt,
            response);
    }

    /// <inheritdoc />
    public async Task<SyncSnapshotResponse<MyProfileResponse>?> GetProfileAsync(
        CancellationToken cancellationToken = default)
    {
        var userIdResult = _currentUser.RequireUserId();
        if (userIdResult.IsFailure)
        {
            return null;
        }

        var userId = userIdResult.Value;

        var profile = await _context.Users
            .AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => new MyProfileResponse(
                user.Id,
                (string)user.Email,
                user.FirstName,
                user.LastName,
                user.PhoneNumber == null ? null : user.PhoneNumber.Value,
                user.AvatarUrl,
                user.Role,
                user.BarberProfileId,
                user.IsEmailVerified,
                user.IsPhoneVerified,
                user.CreatedAt,
                user.LastLoginAt,
                user.IsAvatarBlocked,
                user.AvatarModerationStatus,
                user.AvatarRejectionReason,
                user.UpdatedAt,
                user.TelegramUsername == null ? null : user.TelegramUsername.Value,
                user.IsTelegramUsernameVerified,
                user.MaxUsername == null ? null : user.MaxUsername.Value))
            .SingleOrDefaultAsync(cancellationToken);

        return profile is null
            ? null
            : new SyncSnapshotResponse<MyProfileResponse>(
                SyncResources.Profile,
                profile.Id,
                profile.UpdatedAt,
                profile);
    }
}
