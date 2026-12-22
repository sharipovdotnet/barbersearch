using BarberSearch.Application.Common;
using BarberSearch.Application.Reviews;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Reviews.Admin;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Reviews.GetReviews;
using BarberSearch.Domain.Reviews;
using CSharpFunctionalExtensions;
using Shared;
using System.Reflection;

namespace BarberSearch.Application.UnitTests.Fakes;

/// <summary>
/// In-memory <see cref="IReviewRepository"/> для тестов обработчиков. Повторный отзыв
/// на ту же бронь отклоняется так же, как это делает уникальный индекс в БД.
/// </summary>
public sealed class FakeReviewRepository : IReviewRepository, IFakeTransactionParticipant
{
    private readonly Dictionary<Guid, Review> _reviews = [];
    private readonly List<AdminReviewResponse> _adminReviews = [];
    private Dictionary<Guid, Review>? _snapshot;

    public IReadOnlyCollection<Review> Reviews => _reviews.Values;

    /// <summary>Ответ <see cref="CountPendingAsync"/>; тест задаёт число сценария сам.</summary>
    public int PendingCount { get; set; }

    /// <summary>Подмена ошибки счётчика очереди модерации.</summary>
    public Failure? CountPendingFailure { get; set; }

    /// <summary>Подмена ошибки админской страницы отзывов.</summary>
    public Failure? AdminPageFailure { get; set; }

    /// <summary>Курсор последнего запроса опубликованной страницы.</summary>
    public ReviewCursor? LastAdminCursor { get; private set; }

    /// <summary>Курсор последнего запроса очереди модерации: сводка просит только <c>null</c>.</summary>
    public ModerationCursor? LastModerationCursor { get; private set; }

    /// <summary>Лимит последнего запроса страницы: сводка просит ровно одну строку.</summary>
    public int? LastModerationLimit { get; private set; }

    /// <summary>
    /// Подмена поведения вставки — для проверки гонки по ключу идемпотентности, которую
    /// в памяти не воспроизвести.
    /// </summary>
    public Func<Review, UnitResult<Failure>>? AddBehavior { get; set; }

    /// <summary>
    /// Подмена чтения по ключу идемпотентности — тест задаёт разные ответы до и после
    /// проигранной вставки.
    /// </summary>
    public Func<Guid, string, Result<Review, Failure>>? OnGetByIdempotencyKey { get; set; }

    public void Add(Review review) => _reviews[review.Id] = review;

    public void AddAdminReview(AdminReviewResponse review) => _adminReviews.Add(review);

    public void BeginTransaction()
        => _snapshot = _reviews.ToDictionary(
            entry => entry.Key,
            entry => Clone(entry.Value));

    public void CommitTransaction() => _snapshot = null;

    public void RollbackTransaction()
    {
        if (_snapshot is null)
        {
            return;
        }

        _reviews.Clear();

        foreach (var entry in _snapshot)
        {
            _reviews[entry.Key] = entry.Value;
        }

        _snapshot = null;
    }

    public Task<Result<Review, Failure>> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
        => Task.FromResult<Result<Review, Failure>>(
            _reviews.TryGetValue(id, out var review)
                ? review
                : new Failure(Error.NotFound(
                    ApiErrorCodes.Review.NotFound,
                    $"Review '{id}' was not found.",
                    id)));

    public Task<Result<Review, Failure>> GetByBookingIdAsync(
        Guid bookingId,
        CancellationToken cancellationToken = default)
    {
        var review = _reviews.Values.FirstOrDefault(x => x.BookingId == bookingId);

        if (review is null)
        {
            return Task.FromResult<Result<Review, Failure>>(new Failure(Error.NotFound(
                ApiErrorCodes.Review.NotFound,
                $"Review of booking '{bookingId}' was not found.",
                bookingId)));
        }

        return Task.FromResult<Result<Review, Failure>>(review);
    }

    public Task<Result<Review, Failure>> GetByIdempotencyKeyAsync(
        Guid userId,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        if (OnGetByIdempotencyKey is { } read)
        {
            return Task.FromResult(read(userId, idempotencyKey));
        }

        var key = Review.NormalizeIdempotencyKey(idempotencyKey);
        var review = _reviews.Values.FirstOrDefault(
            x => x.UserId == userId && x.IdempotencyKey == key);

        if (review is null)
        {
            return Task.FromResult<Result<Review, Failure>>(new Failure(Error.NotFound(
                ApiErrorCodes.Review.NotFound,
                $"Review with idempotency key was not found for user '{userId}'.")));
        }

        return Task.FromResult<Result<Review, Failure>>(review);
    }

    public Task<Result<IReadOnlyList<Review>, Failure>> GetByBarberProfileIdAsync(
        Guid barberProfileId,
        int page,
        int pageSize,
        bool onlyPublished = true,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<ReviewResponse>, Failure>> GetPublishedPageAsync(
        Guid barberProfileId,
        ReviewCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        IEnumerable<Review> query = _reviews.Values
            .Where(review => review.BarberProfileId == barberProfileId && review.IsPublished);

        if (cursor is { } position)
        {
            query = query.Where(review =>
                review.CreatedAt < position.CreatedAt
                || (review.CreatedAt == position.CreatedAt
                    && review.Id.CompareTo(position.Id) > 0));
        }

        IReadOnlyList<ReviewResponse> rows = query
            .OrderByDescending(review => review.CreatedAt)
            .ThenBy(review => review.Id)
            .Take(limit)
            .Select(ToResponse)
            .ToList();

        return Task.FromResult(
            Result.Success<IReadOnlyList<ReviewResponse>, Failure>(rows));
    }

    public Task<Result<IReadOnlyList<ReviewResponse>, Failure>> GetModerationPageAsync(
        ModerationCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        IEnumerable<Review> query = _reviews.Values.Where(review => !review.IsPublished);

        // Порядок и keyset — по моменту входа в очередь, как в БД.
        if (cursor is { } position)
        {
            query = query.Where(review =>
                review.UpdatedAt > position.AwaitingSince
                || (review.UpdatedAt == position.AwaitingSince
                    && review.Id.CompareTo(position.Id) > 0));
        }

        IReadOnlyList<ReviewResponse> rows = query
            .OrderBy(review => review.UpdatedAt)
            .ThenBy(review => review.Id)
            .Take(limit)
            .Select(ToResponse)
            .ToList();

        return Task.FromResult(
            Result.Success<IReadOnlyList<ReviewResponse>, Failure>(rows));
    }

    /// <summary>
    /// Страница «мои отзывы»: фильтр по автору, оба статуса, порядок и keyset как в БД.
    /// </summary>
    /// <remarks>
    /// Контекст визита фейк не моделирует — у <see cref="Review"/> его нет; он подставляется
    /// заглушкой. Реальные имена барбера, услуги и салона проверяет интеграционный тест.
    /// </remarks>
    public Task<Result<IReadOnlyList<MyReviewResponse>, Failure>> GetMyPageAsync(
        Guid userId,
        ReviewCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            return Task.FromResult<Result<IReadOnlyList<MyReviewResponse>, Failure>>(
                new Failure(Error.Validation(
                    ApiErrorCodes.Review.PageLimitInvalid,
                    "Page limit must be positive.",
                    nameof(limit))));
        }

        IEnumerable<Review> query = _reviews.Values
            .Where(review => review.UserId == userId);

        if (cursor is { } position)
        {
            query = query.Where(review =>
                review.CreatedAt < position.CreatedAt
                || (review.CreatedAt == position.CreatedAt
                    && review.Id.CompareTo(position.Id) > 0));
        }

        IReadOnlyList<MyReviewResponse> rows = query
            .OrderByDescending(review => review.CreatedAt)
            .ThenBy(review => review.Id)
            .Take(limit)
            .Select(ToMyResponse)
            .ToList();

        return Task.FromResult(
            Result.Success<IReadOnlyList<MyReviewResponse>, Failure>(rows));
    }

    public Task<Result<int, Failure>> CountPendingAsync(
        CancellationToken cancellationToken = default)
        => Task.FromResult(CountPendingFailure is { } failure
            ? Result.Failure<int, Failure>(failure)
            : Result.Success<int, Failure>(PendingCount));

    public Task<Result<IReadOnlyList<AdminReviewResponse>, Failure>> GetAdminModerationPageAsync(
        ModerationCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        LastModerationCursor = cursor;
        LastModerationLimit = limit;

        if (AdminPageFailure is { } failure)
        {
            return Task.FromResult<Result<IReadOnlyList<AdminReviewResponse>, Failure>>(failure);
        }

        if (limit <= 0)
        {
            return Task.FromResult<Result<IReadOnlyList<AdminReviewResponse>, Failure>>(
                new Failure(Error.Validation(
                    ApiErrorCodes.Review.PageLimitInvalid,
                    "Page limit must be positive.",
                    nameof(limit))));
        }

        IEnumerable<AdminReviewResponse> query = _adminReviews
            .Where(review => !review.IsPublished);

        if (cursor is { } position)
        {
            query = query.Where(review =>
                review.UpdatedAt > position.AwaitingSince
                || (review.UpdatedAt == position.AwaitingSince
                    && review.Id.CompareTo(position.Id) > 0));
        }

        IReadOnlyList<AdminReviewResponse> rows = query
            .OrderBy(review => review.UpdatedAt)
            .ThenBy(review => review.Id)
            .Take(limit)
            .ToList();

        return Task.FromResult(
            Result.Success<IReadOnlyList<AdminReviewResponse>, Failure>(rows));
    }

    public Task<Result<IReadOnlyList<AdminReviewResponse>, Failure>> GetAdminPublishedPageAsync(
        ReviewCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        LastAdminCursor = cursor;

        if (AdminPageFailure is { } failure)
        {
            return Task.FromResult<Result<IReadOnlyList<AdminReviewResponse>, Failure>>(failure);
        }

        if (limit <= 0)
        {
            return Task.FromResult<Result<IReadOnlyList<AdminReviewResponse>, Failure>>(
                new Failure(Error.Validation(
                    ApiErrorCodes.Review.PageLimitInvalid,
                    "Page limit must be positive.",
                    nameof(limit))));
        }

        IEnumerable<AdminReviewResponse> query = _adminReviews
            .Where(review => review.IsPublished);

        if (cursor is { } position)
        {
            query = query.Where(review =>
                review.CreatedAt < position.CreatedAt
                || (review.CreatedAt == position.CreatedAt
                    && review.Id.CompareTo(position.Id) > 0));
        }

        IReadOnlyList<AdminReviewResponse> rows = query
            .OrderByDescending(review => review.CreatedAt)
            .ThenBy(review => review.Id)
            .Take(limit)
            .ToList();

        return Task.FromResult(
            Result.Success<IReadOnlyList<AdminReviewResponse>, Failure>(rows));
    }

    public Task<Result<AdminReviewResponse, Failure>> GetAdminByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var review = _adminReviews.FirstOrDefault(candidate => candidate.Id == id);

        if (review is null)
        {
            return Task.FromResult<Result<AdminReviewResponse, Failure>>(
                new Failure(Error.NotFound(
                    ApiErrorCodes.Review.NotFound,
                    $"Review '{id}' was not found.",
                    id)));
        }

        return Task.FromResult(Result.Success<AdminReviewResponse, Failure>(review));
    }

    public Task<Result<ReviewRatingSummary, Failure>> GetRatingSummaryAsync(
        Guid barberProfileId,
        CancellationToken cancellationToken = default)
    {
        var published = _reviews.Values
            .Where(review => review.BarberProfileId == barberProfileId && review.IsPublished)
            .ToList();

        if (published.Count == 0)
        {
            return Task.FromResult(
                Result.Success<ReviewRatingSummary, Failure>(new ReviewRatingSummary(null, 0)));
        }

        var average = published.Average(review => (decimal)review.Rating);

        return Task.FromResult(
            Result.Success<ReviewRatingSummary, Failure>(
                new ReviewRatingSummary(average, published.Count)));
    }

    public Task<UnitResult<Failure>> AddAsync(
        Review review,
        CancellationToken cancellationToken = default)
    {
        if (AddBehavior is { } behavior)
        {
            return Task.FromResult(behavior(review));
        }

        var duplicateKey = review.IdempotencyKey is not null
            && _reviews.Values.Any(x =>
                x.UserId == review.UserId && x.IdempotencyKey == review.IdempotencyKey);

        if (duplicateKey || _reviews.Values.Any(x => x.BookingId == review.BookingId))
        {
            return Task.FromResult(UnitResult.Failure<Failure>(new Failure(Error.Conflict(
                ApiErrorCodes.Review.AddUniqueViolation,
                "A review for this booking already exists."))));
        }

        _reviews[review.Id] = review;

        return Task.FromResult(UnitResult.Success<Failure>());
    }

    public Task<UnitResult<Failure>> UpdateAsync(
        Review review,
        CancellationToken cancellationToken = default)
        => Task.FromResult(UnitResult.Success<Failure>());

    public Task<UnitResult<Failure>> DeleteAsync(
        Review review,
        CancellationToken cancellationToken = default)
    {
        _reviews.Remove(review.Id);

        return Task.FromResult(UnitResult.Success<Failure>());
    }

    private static Review Clone(Review review)
    {
        var memberwiseClone = typeof(object).GetMethod(
            "MemberwiseClone",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        return (Review)memberwiseClone.Invoke(review, null)!;
    }

    private static ReviewResponse ToResponse(Review review)
        => new(
            review.Id,
            review.BarberProfileId,
            review.UserId,
            review.BookingId,
            review.Rating,
            review.Text,
            review.IsPublished,
            review.CreatedAt,
            review.UpdatedAt);

    private static MyReviewResponse ToMyResponse(Review review)
        => new(
            review.Id,
            review.Rating,
            review.Text,
            review.IsPublished,
            review.CreatedAt,
            review.UpdatedAt,
            new MyReviewBarberResponse(review.BarberProfileId, "Fake Barber"),
            new MyReviewVisitResponse(
                review.BookingId,
                review.CreatedAt,
                "UTC",
                0m,
                "Fake service",
                "Fake salon"));
}
