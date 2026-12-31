using BarberSearch.Application.SupportRequests;
using BarberSearch.Application.Sync;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Bookings;
using BarberSearch.Infrastructure.Postgresql.Sync;
using Microsoft.EntityFrameworkCore;

namespace BarberSearch.Infrastructure.Postgresql.Repositories;

/// <summary>
/// Репозиторий delta-синхронизации пользовательских данных.
/// </summary>
/// <remarks>
/// <para>
/// Чтение keyset по <c>(at, id)</c> в возрастающем порядке: <c>at</c> — <c>updated_at</c>
/// живой строки или <c>deleted_at</c> tombstone, <c>id</c> — идентификатор сущности
/// (для избранного — профиль барбера, а не строка избранного). Без курсора возвращаются
/// только живые строки; с курсором живые и tombstone объединяются слиянием двух
/// упорядоченных выборок, каждая из которых ограничена <c>limit</c> — глобальная первая
/// <c>limit</c> строк получается корректно без UNION в SQL.
/// </para>
/// <para>
/// Все запросы читают без отслеживания: delta ничего не меняет. Владелец приходит из
/// обработчика Application (claim <c>sub</c>), а не из запроса.
/// </para>
/// </remarks>
public sealed class SyncRepository : ISyncRepository
{
    private readonly ApplicationDbContext _context;

    public SyncRepository(ApplicationDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;
    }

    /// <inheritdoc />
    public async Task<SyncPage<BookingResponse>> GetBookingsAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var query = _context.Bookings
            .AsNoTracking()
            .Where(booking => booking.UserId == userId);

        if (cursor is { } position)
        {
            var at = position.At;
            var id = position.Id;
            query = query.Where(booking =>
                booking.UpdatedAt > at
                || (booking.UpdatedAt == at && booking.Id.CompareTo(id) > 0));
        }

        var rows = await query
            .OrderBy(booking => booking.UpdatedAt)
            .ThenBy(booking => booking.Id)
            .Take(limit)
            .Select(booking => new BookingSyncRow(
                booking.Id,
                booking.UpdatedAt,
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
                _context.Reviews.Any(review => review.BookingId == booking.Id)))
            .ToListAsync(cancellationToken);

        // Рабочий телефон мастера — тем же узким чтением по странице, что и в списке броней:
        // join в keyset-запрос изменил бы его SQL, а телефон нужен только строкам ответа.
        var barberProfileIds = rows
            .Select(row => row.BarberProfileId)
            .Distinct()
            .ToList();

        var phones = barberProfileIds.Count == 0
            ? new Dictionary<Guid, string?>()
            : await _context.BarberProfiles
                .AsNoTracking()
                .Where(profile => barberProfileIds.Contains(profile.Id))
                .Select(profile => new
                {
                    profile.Id,
                    Phone = profile.PhoneNumber == null ? null : profile.PhoneNumber.Value
                })
                .ToDictionaryAsync(row => row.Id, row => row.Phone, cancellationToken);

        var changes = rows
            .Select(row => new SyncChange<BookingResponse>(
                row.Id,
                row.UpdatedAt,
                false,
                new BookingResponse(
                    row.Id,
                    row.UserId,
                    row.BarberProfileId,
                    row.BarberServiceId,
                    row.SalonId,
                    row.StartAt,
                    row.EndAt,
                    row.Price,
                    row.Status,
                    row.IdempotencyKey,
                    row.CustomerNote,
                    row.BarberNote,
                    row.CancellationReason,
                    row.CreatedAt,
                    row.HasReview,
                    phones.GetValueOrDefault(row.BarberProfileId),
                    row.UpdatedAt)))
            .ToList();

        return new SyncPage<BookingResponse>(changes);
    }

    /// <inheritdoc />
    public async Task<SyncPage<FavoriteBarberResponse>> GetFavoritesAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var rows = await UserRepository.BuildSyncFavoritesQuery(
                _context,
                userId,
                cursor?.At,
                cursor?.Id,
                limit)
            .ToListAsync(cancellationToken);

        var live = rows
            .Select(row => new SyncChange<FavoriteBarberResponse>(
                row.BarberProfileId,
                row.UpdatedAt,
                false,
                new FavoriteBarberResponse(
                    row.BarberProfileId,
                    row.DisplayName,
                    row.AvatarUrl,
                    row.Grade,
                    row.Rating,
                    row.ReviewsCount,
                    row.IsVerified,
                    row.IsActive,
                    row.PrimarySalonName,
                    row.City,
                    row.PrimaryPlaceKind,
                    row.AddedAt)))
            .ToList();

        if (cursor is null)
        {
            return new SyncPage<FavoriteBarberResponse>(live);
        }

        var deleted = await GetTombstonesAsync<FavoriteBarberResponse>(
            userId,
            SyncResources.Tombstoned.Favorites,
            cursor,
            limit,
            cancellationToken);

        return new SyncPage<FavoriteBarberResponse>(Merge(live, deleted, limit));
    }

    /// <inheritdoc />
    public async Task<SyncPage<MyReviewResponse>> GetReviewsAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var rows = await ReviewRepository.BuildSyncReviewsQuery(
                _context,
                userId,
                cursor?.At,
                cursor?.Id,
                limit)
            .ToListAsync(cancellationToken);

        var live = rows
            .Select(row => new SyncChange<MyReviewResponse>(
                row.Id,
                row.UpdatedAt,
                false,
                ReviewRepository.ToMyResponse(row)))
            .ToList();

        if (cursor is null)
        {
            return new SyncPage<MyReviewResponse>(live);
        }

        var deleted = await GetTombstonesAsync<MyReviewResponse>(
            userId,
            SyncResources.Tombstoned.Reviews,
            cursor,
            limit,
            cancellationToken);

        return new SyncPage<MyReviewResponse>(Merge(live, deleted, limit));
    }

    /// <inheritdoc />
    public async Task<SyncPage<MyProfileResponse>> GetProfileAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var query = _context.Users
            .AsNoTracking()
            .Where(user => user.Id == userId);

        if (cursor is { } position)
        {
            var at = position.At;
            var id = position.Id;
            query = query.Where(user =>
                user.UpdatedAt > at
                || (user.UpdatedAt == at && user.Id.CompareTo(id) > 0));
        }

        var rows = await query
            .OrderBy(user => user.UpdatedAt)
            .ThenBy(user => user.Id)
            .Take(limit)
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
            .ToListAsync(cancellationToken);

        var changes = rows
            .Select(profile => new SyncChange<MyProfileResponse>(
                profile.Id,
                profile.UpdatedAt,
                false,
                profile))
            .ToList();

        return new SyncPage<MyProfileResponse>(changes);
    }

    /// <inheritdoc />
    public async Task<SyncPage<SupportRequestDetailResponse>> GetSupportAsync(
        Guid userId,
        SyncCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var query = _context.SupportRequests
            .AsNoTracking()
            .Include(request => request.Messages)
            .Where(request => request.UserId == userId);

        if (cursor is { } position)
        {
            var at = position.At;
            var id = position.Id;
            query = query.Where(request =>
                request.UpdatedAt > at
                || (request.UpdatedAt == at && request.Id.CompareTo(id) > 0));
        }

        var rows = await query
            .OrderBy(request => request.UpdatedAt)
            .ThenBy(request => request.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

        var changes = rows
            .Select(request => new SyncChange<SupportRequestDetailResponse>(
                request.Id,
                request.UpdatedAt,
                false,
                SupportRequestMapper.ToDetail(request)))
            .ToList();

        return new SyncPage<SupportRequestDetailResponse>(changes);
    }

    /// <summary>
    /// Tombstone-строки ресурса владельца после позиции курсора в порядке <c>(deleted_at, entity_id)</c>.
    /// </summary>
    private async Task<List<SyncChange<T>>> GetTombstonesAsync<T>(
        Guid userId,
        string resource,
        SyncCursor cursor,
        int limit,
        CancellationToken cancellationToken) where T : class
    {
        var at = cursor.At;
        var id = cursor.Id;

        var rows = await _context.SyncTombstones
            .AsNoTracking()
            .Where(tombstone =>
                tombstone.UserId == userId
                && tombstone.Resource == resource
                && (tombstone.DeletedAt > at
                    || (tombstone.DeletedAt == at && tombstone.EntityId.CompareTo(id) > 0)))
            .OrderBy(tombstone => tombstone.DeletedAt)
            .ThenBy(tombstone => tombstone.EntityId)
            .Take(limit)
            .ToListAsync(cancellationToken);

        return rows
            .Select(tombstone => new SyncChange<T>(
                tombstone.EntityId,
                tombstone.DeletedAt,
                true,
                null))
            .ToList();
    }

    /// <summary>
    /// Сливает две упорядоченные выборки по <c>(at, id)</c> и отрезает <paramref name="limit"/>
    /// строк. Идентификатор сравнивается строкой канонического UUID: это тот же порядок
    /// байтов, что у <c>uuid</c> в PostgreSQL, поэтому слияние совпадает с порядком SQL.
    /// </summary>
    private static List<SyncChange<T>> Merge<T>(
        IEnumerable<SyncChange<T>> live,
        IEnumerable<SyncChange<T>> deleted,
        int limit) where T : class
        => live
            .Concat(deleted)
            .OrderBy(change => change.At)
            .ThenBy(change => change.Id.ToString(), StringComparer.Ordinal)
            .Take(limit)
            .ToList();

    /// <summary>
    /// Плоская строка брони для delta-проекции до сборки <see cref="BookingResponse"/>.
    /// </summary>
    private sealed record BookingSyncRow(
        Guid Id,
        DateTimeOffset UpdatedAt,
        Guid? UserId,
        Guid BarberProfileId,
        Guid BarberServiceId,
        Guid SalonId,
        DateTimeOffset StartAt,
        DateTimeOffset EndAt,
        decimal Price,
        BookingStatus Status,
        string IdempotencyKey,
        string? CustomerNote,
        string? BarberNote,
        string? CancellationReason,
        DateTimeOffset CreatedAt,
        bool HasReview);
}
