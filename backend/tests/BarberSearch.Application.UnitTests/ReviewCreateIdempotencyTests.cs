using BarberSearch.Application.Common;
using BarberSearch.Application.Reviews.CreateReview;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Reviews;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging.Abstractions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Идемпотентное создание отзыва по необязательному ключу: повтор с тем же телом возвращает
/// уже созданный отзыв, другое тело — конфликт, гонка уникальности перечитывается.
/// </summary>
public class ReviewCreateIdempotencyTests
{
    private static readonly Guid SalonId = Guid.CreateVersion7();

    [Fact]
    public async Task Create_ReplayWithSameKeyAndPayload_ReturnsExistingIdWithoutSecondInsert()
    {
        var clientId = Guid.CreateVersion7();
        var booking = CreateCompletedBooking(clientId);
        var bookings = new FakeBookingRepository();
        bookings.Add(booking);
        var reviews = new FakeReviewRepository();
        var handler = CreateHandler(bookings, reviews, clientId);
        var command = new CreateReviewCommand(booking.Id, 5, "Great haircut", "review-key");

        var first = await handler.Handle(command, CancellationToken.None);
        var second = await handler.Handle(command, CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(first.Value.IsNew);
        Assert.True(second.IsSuccess);
        Assert.False(second.Value.IsNew);
        Assert.Equal(first.Value.Value, second.Value.Value);
        Assert.Single(reviews.Reviews);
    }

    [Fact]
    public async Task Create_WithSameKeyAndDifferentPayload_ReturnsIdempotencyConflict()
    {
        var clientId = Guid.CreateVersion7();
        var booking = CreateCompletedBooking(clientId);
        var bookings = new FakeBookingRepository();
        bookings.Add(booking);
        var reviews = new FakeReviewRepository();
        var handler = CreateHandler(bookings, reviews, clientId);

        var first = await handler.Handle(
            new CreateReviewCommand(booking.Id, 5, "Great haircut", "review-key"),
            CancellationToken.None);
        var second = await handler.Handle(
            new CreateReviewCommand(booking.Id, 4, "Changed", "review-key"),
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsFailure);
        Assert.Equal(ErrorType.CONFLICT, second.Error.Errors[0].Type);
        Assert.Equal(ApiErrorCodes.Review.CreateIdempotencyConflict, second.Error.Errors[0].Code);
        Assert.Single(reviews.Reviews);
    }

    [Fact]
    public async Task Create_WithKeyWhitespace_NormalizesKeyAndReplays()
    {
        var clientId = Guid.CreateVersion7();
        var booking = CreateCompletedBooking(clientId);
        var bookings = new FakeBookingRepository();
        bookings.Add(booking);
        var reviews = new FakeReviewRepository();
        var handler = CreateHandler(bookings, reviews, clientId);

        var first = await handler.Handle(
            new CreateReviewCommand(booking.Id, 5, "Great haircut", "  review-key  "),
            CancellationToken.None);
        var second = await handler.Handle(
            new CreateReviewCommand(booking.Id, 5, "Great haircut", "review-key"),
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.False(second.Value.IsNew);
        var stored = Assert.Single(reviews.Reviews);
        Assert.Equal("review-key", stored.IdempotencyKey);
        Assert.Equal(first.Value.Value, second.Value.Value);
    }

    [Fact]
    public async Task Create_WithTooLongKey_ReturnsValidationBeforeRepositoryAccess()
    {
        var clientId = Guid.CreateVersion7();
        var booking = CreateCompletedBooking(clientId);
        var bookings = new FakeBookingRepository();
        bookings.Add(booking);
        var reviews = new FakeReviewRepository();
        var handler = CreateHandler(bookings, reviews, clientId);

        var result = await handler.Handle(
            new CreateReviewCommand(
                booking.Id,
                5,
                "Great haircut",
                new string('a', Constants.MAX_IDEMPOTENCY_KEY_LENGTH + 1)),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.VALIDATION, result.Error.Errors[0].Type);
        Assert.Equal(ApiErrorCodes.Review.CreateIdempotencyKeyInvalid, result.Error.Errors[0].Code);
        Assert.Empty(reviews.Reviews);
    }

    [Fact]
    public async Task Create_WhenUniqueIndexRace_ReturnsWinnerReview()
    {
        var clientId = Guid.CreateVersion7();
        var booking = CreateCompletedBooking(clientId);
        var bookings = new FakeBookingRepository();
        bookings.Add(booking);
        var reviews = new FakeReviewRepository();
        var winner = Review.Create(booking, clientId, 5, "Great haircut", "race-key").Value;
        var reads = 0;
        reviews.OnGetByIdempotencyKey = (_, _) =>
        {
            reads++;

            return reads == 1
                ? Result.Failure<Review, Failure>(new Failure(Error.NotFound(
                    ApiErrorCodes.Review.NotFound,
                    "Not found.")))
                : Result.Success<Review, Failure>(winner);
        };
        reviews.AddBehavior = _ => UnitResult.Failure<Failure>(new Failure(Error.Conflict(
            ApiErrorCodes.Review.AddUniqueViolation,
            "race")));
        var handler = CreateHandler(bookings, reviews, clientId);

        var result = await handler.Handle(
            new CreateReviewCommand(booking.Id, 5, "Great haircut", "race-key"),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.IsNew);
        Assert.Equal(winner.Id, result.Value.Value);
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task Create_WhenUniqueIndexRaceWithDifferentPayload_ReturnsConflict()
    {
        var clientId = Guid.CreateVersion7();
        var booking = CreateCompletedBooking(clientId);
        var bookings = new FakeBookingRepository();
        bookings.Add(booking);
        var reviews = new FakeReviewRepository();
        var winner = Review.Create(booking, clientId, 1, "Other", "race-key").Value;
        var reads = 0;
        reviews.OnGetByIdempotencyKey = (_, _) =>
        {
            reads++;

            return reads == 1
                ? Result.Failure<Review, Failure>(new Failure(Error.NotFound(
                    ApiErrorCodes.Review.NotFound,
                    "Not found.")))
                : Result.Success<Review, Failure>(winner);
        };
        reviews.AddBehavior = _ => UnitResult.Failure<Failure>(new Failure(Error.Conflict(
            ApiErrorCodes.Review.AddUniqueViolation,
            "race")));
        var handler = CreateHandler(bookings, reviews, clientId);

        var result = await handler.Handle(
            new CreateReviewCommand(booking.Id, 5, "Great haircut", "race-key"),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodes.Review.CreateIdempotencyConflict, result.Error.Errors[0].Code);
    }

    private static CreateReviewHandler CreateHandler(
        FakeBookingRepository bookings,
        FakeReviewRepository reviews,
        Guid userId)
        => new(
            bookings,
            reviews,
            new FakeUnitOfWork(reviews),
            new FakeCurrentUser(userId),
            NullLogger<CreateReviewHandler>.Instance);

    private static Booking CreateCompletedBooking(Guid clientId)
    {
        var startAt = DateTimeOffset.UtcNow.AddHours(-2);
        var booking = Booking.Create(
            clientId,
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            SalonId,
            startAt,
            startAt.AddMinutes(45),
            1500m,
            $"key-{Guid.NewGuid()}").Value;

        booking.Confirm();
        booking.Complete();

        return booking;
    }
}
