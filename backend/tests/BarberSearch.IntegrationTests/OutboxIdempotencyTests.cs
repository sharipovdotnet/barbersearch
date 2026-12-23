using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BarberSearch.Contracts.Bookings.CancelBooking;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Reviews.CreateReview;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Push;
using BarberSearch.Domain.Reviews;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shared;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Идемпотентность офлайн-очереди на реальной PostgreSQL: повтор создания отзыва и
/// обращения, повтор отмены брони, повтор сообщения в закрытом обращении и гонки
/// одновременных запросов с одним ключом.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class OutboxIdempotencyTests
{
    private const string REVIEWS = "api/v1/reviews";
    private const string SUPPORT_REQUESTS = "api/v1/support/requests";
    private const string ADMIN_SUPPORT_REQUESTS = "api/v1/admin/support/requests";
    private const string BOOKINGS = "api/v1/bookings";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresFixture _database;

    public OutboxIdempotencyTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task ReviewCreate_ReplayWithSameKey_ReturnsSameReviewAndKeylessRequestKeepsLegacy409()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Outbox Review Barber");
        var customer = await app.CreateUserAsync(
            $"outbox-review-{Guid.NewGuid():N}@barbersearch.test");
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddHours(-2),
            BookingStatus.Completed);
        var legacyBooking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddHours(-4),
            BookingStatus.Completed);

        await app.AuthenticateAsync(customer.Email.Value);

        Guid reviewId;
        using (var create = await TestApp.PostJsonAsync(
                   app.Client,
                   REVIEWS,
                   new CreateReviewRequest(booking.Id, 5, "Great haircut", "review-key")))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            reviewId = (await ReadAsync<CreatedResourceResponse>(create)).Id;
        }

        using (var replay = await TestApp.PostJsonAsync(
                   app.Client,
                   REVIEWS,
                   new CreateReviewRequest(booking.Id, 5, "Great haircut", "review-key")))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(reviewId, (await ReadAsync<CreatedResourceResponse>(replay)).Id);
        }

        using (var conflict = await TestApp.PostJsonAsync(
                   app.Client,
                   REVIEWS,
                   new CreateReviewRequest(booking.Id, 4, "Other text", "review-key")))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Contains(
                "review.create.idempotencyConflict",
                await conflict.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        // Клиент без нового поля: первый запрос — 201, второй — прежний 409 uniqueViolation.
        using (var legacy = await TestApp.PostJsonAsync(
                   app.Client,
                   REVIEWS,
                   new CreateReviewRequest(legacyBooking.Id, 4, "Legacy review")))
        {
            Assert.Equal(HttpStatusCode.Created, legacy.StatusCode);
        }

        using (var legacyAgain = await TestApp.PostJsonAsync(
                   app.Client,
                   REVIEWS,
                   new CreateReviewRequest(legacyBooking.Id, 4, "Legacy review")))
        {
            Assert.Equal(HttpStatusCode.Conflict, legacyAgain.StatusCode);
            Assert.Contains(
                "review.add.uniqueViolation",
                await legacyAgain.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(2, await db.Reviews.AsNoTracking().CountAsync());
    }

    [Fact(Timeout = 180_000)]
    public async Task SupportRequestCreate_ReplayAfterCloseAndKeylessRequestKeepContract()
    {
        await using var app = await TestApp.StartAsync(_database);
        var customer = await app.CreateUserAsync(
            $"outbox-support-{Guid.NewGuid():N}@barbersearch.test");
        var admin = await app.CreateUserAsync(
            $"outbox-support-admin-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Admin);
        var legacyCustomer = await app.CreateUserAsync(
            $"outbox-support-legacy-{Guid.NewGuid():N}@barbersearch.test");

        await app.AuthenticateAsync(customer.Email.Value);

        Guid requestId;
        Guid firstMessageId;
        using (var create = await TestApp.PostJsonAsync(
                   app.Client,
                   SUPPORT_REQUESTS,
                   new CreateSupportRequestRequest(
                       SupportTopic.Booking,
                       "  Помогите с записью  ",
                       "c-1",
                       "request-key")))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            var detail = await ReadAsync<SupportRequestDetailResponse>(create);
            requestId = detail.Id;
            firstMessageId = Assert.Single(detail.Messages).Id;
        }

        using (var replay = await TestApp.PostJsonAsync(
                   app.Client,
                   SUPPORT_REQUESTS,
                   new CreateSupportRequestRequest(
                       SupportTopic.Booking,
                       "Помогите с записью",
                       "c-1",
                       "request-key")))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(requestId, (await ReadAsync<SupportRequestDetailResponse>(replay)).Id);
        }

        using (var conflict = await TestApp.PostJsonAsync(
                   app.Client,
                   SUPPORT_REQUESTS,
                   new CreateSupportRequestRequest(
                       SupportTopic.Other,
                       "Другое тело",
                       "c-1",
                       "request-key")))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Contains(
                "support.request.idempotencyConflict",
                await conflict.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        await app.AuthenticateAsync(admin.Email.Value);
        using (var close = await app.Client.PostAsync(
                   $"{ADMIN_SUPPORT_REQUESTS}/{requestId}/close",
                   null))
        {
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        }

        await app.AuthenticateAsync(customer.Email.Value);

        using (var replayClosed = await TestApp.PostJsonAsync(
                   app.Client,
                   SUPPORT_REQUESTS,
                   new CreateSupportRequestRequest(
                       SupportTopic.Booking,
                       "Помогите с записью",
                       "c-1",
                       "request-key")))
        {
            Assert.Equal(HttpStatusCode.OK, replayClosed.StatusCode);
            var detail = await ReadAsync<SupportRequestDetailResponse>(replayClosed);
            Assert.Equal(requestId, detail.Id);
            Assert.Equal(SupportRequestStatus.Closed, detail.Status);
        }

        // Повтор первого сообщения в закрытом обращении — 200 с тем же сообщением;
        // новое сообщение — прежний 409 closed.
        using (var replayMessage = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{SUPPORT_REQUESTS}/{requestId}/messages",
                   new SendSupportMessageRequest("Другой текст", "c-1")))
        {
            Assert.Equal(HttpStatusCode.OK, replayMessage.StatusCode);
            Assert.Equal(
                firstMessageId,
                (await ReadAsync<SupportMessageResponse>(replayMessage)).Id);
        }

        using (var closedMessage = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{SUPPORT_REQUESTS}/{requestId}/messages",
                   new SendSupportMessageRequest("Новое", "c-2")))
        {
            Assert.Equal(HttpStatusCode.Conflict, closedMessage.StatusCode);
            Assert.Contains(
                "support.request.closed",
                await closedMessage.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        // Клиент без нового поля: создание 201, повтор — 409 alreadyActive.
        await app.AuthenticateAsync(legacyCustomer.Email.Value);
        using (var legacy = await TestApp.PostJsonAsync(
                   app.Client,
                   SUPPORT_REQUESTS,
                   new CreateSupportRequestRequest(
                       SupportTopic.Other,
                       "Legacy request",
                       "legacy-c-1")))
        {
            Assert.Equal(HttpStatusCode.Created, legacy.StatusCode);
        }

        using (var legacyAgain = await TestApp.PostJsonAsync(
                   app.Client,
                   SUPPORT_REQUESTS,
                   new CreateSupportRequestRequest(
                       SupportTopic.Other,
                       "Legacy request",
                       "legacy-c-1")))
        {
            Assert.Equal(HttpStatusCode.Conflict, legacyAgain.StatusCode);
            Assert.Contains(
                "support.request.alreadyActive",
                await legacyAgain.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(2, await db.SupportRequests.AsNoTracking().CountAsync());
    }

    [Fact(Timeout = 180_000)]
    public async Task BookingCancel_ReplayWithSameKey_ReturnsNoContentWithoutDuplicateNotifications()
    {
        await using var app = await TestApp.StartAsync(
            _database,
            new Dictionary<string, string?>
            {
                ["Push__Enabled"] = "true",
                ["Push__IntervalSeconds"] = "3600"
            });
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Outbox Cancel Barber");
        var customer = await app.CreateUserAsync(
            $"outbox-cancel-{Guid.NewGuid():N}@barbersearch.test");
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            FutureStart(2, 10),
            BookingStatus.Confirmed);
        var legacyBooking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            FutureStart(3, 10),
            BookingStatus.Confirmed);

        await app.AuthenticateAsync(customer.Email.Value);

        using (var cancelled = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{BOOKINGS}/{booking.Id}/cancellation",
                   new CancelBookingRequest(null, "cancel-key")))
        {
            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        }

        using (var replay = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{BOOKINGS}/{booking.Id}/cancellation",
                   new CancelBookingRequest(null, "cancel-key")))
        {
            Assert.Equal(HttpStatusCode.NoContent, replay.StatusCode);
        }

        using (var otherKey = await TestApp.PostJsonAsync(
                   app.Client,
                   $"{BOOKINGS}/{booking.Id}/cancellation",
                   new CancelBookingRequest(null, "other-key")))
        {
            Assert.Equal(HttpStatusCode.Conflict, otherKey.StatusCode);
            Assert.Contains(
                "booking.cancel.invalidStatus",
                await otherKey.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        // Старый клиент без ключа отменяет другую бронь пустым телом — 204.
        using (var legacy = await app.Client.PostAsync(
                   $"{BOOKINGS}/{legacyBooking.Id}/cancellation",
                   null))
        {
            Assert.Equal(HttpStatusCode.NoContent, legacy.StatusCode);
        }

        var push = new PushTestData(app);
        var customerRows = await push.GetNotificationsAsync(customer.Id);
        var barberRows = await push.GetNotificationsAsync(barber.User.Id);
        Assert.Single(
            customerRows,
            row => row.Kind == PushNotificationKind.BookingCancelledByCustomer
                && row.BookingId == booking.Id);
        Assert.Single(
            barberRows,
            row => row.Kind == PushNotificationKind.BarberBookingCancelled
                && row.BookingId == booking.Id);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stored = await db.Bookings
            .AsNoTracking()
            .SingleAsync(item => item.Id == booking.Id);
        Assert.Equal(BookingStatus.Cancelled, stored.Status);
        Assert.Equal("cancel-key", stored.CancellationIdempotencyKey);
        var legacyStored = await db.Bookings
            .AsNoTracking()
            .SingleAsync(item => item.Id == legacyBooking.Id);
        Assert.Equal(BookingStatus.Cancelled, legacyStored.Status);
        Assert.Null(legacyStored.CancellationIdempotencyKey);
    }

    [Fact(Timeout = 180_000)]
    public async Task Concurrent_requests_with_same_key_leave_one_resource_and_one_result()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Outbox Concurrency Barber");
        var customer = await app.CreateUserAsync(
            $"outbox-concurrency-{Guid.NewGuid():N}@barbersearch.test");
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddHours(-2),
            BookingStatus.Completed);

        var tokens = await app.LoginAsync(customer.Email.Value);
        using var clientA = CreateBearerClient(app, tokens.AccessToken);
        using var clientB = CreateBearerClient(app, tokens.AccessToken);

        var reviewRequests = await Task.WhenAll(
            TestApp.PostJsonAsync(
                clientA,
                REVIEWS,
                new CreateReviewRequest(booking.Id, 5, "Great", "concurrent-review-key")),
            TestApp.PostJsonAsync(
                clientB,
                REVIEWS,
                new CreateReviewRequest(booking.Id, 5, "Great", "concurrent-review-key")));
        try
        {
            var statuses = reviewRequests.Select(response => response.StatusCode).ToArray();
            Assert.Contains(HttpStatusCode.Created, statuses);
            Assert.Contains(HttpStatusCode.OK, statuses);
            var ids = await Task.WhenAll(reviewRequests.Select(response =>
                ReadAsync<CreatedResourceResponse>(response)));
            Assert.Single(ids.Select(body => body.Id).Distinct());
        }
        finally
        {
            foreach (var response in reviewRequests)
            {
                response.Dispose();
            }
        }

        var supportRequests = await Task.WhenAll(
            TestApp.PostJsonAsync(
                clientA,
                SUPPORT_REQUESTS,
                new CreateSupportRequestRequest(
                    SupportTopic.Other,
                    "Concurrent",
                    "concurrent-c-1",
                    "concurrent-support-key")),
            TestApp.PostJsonAsync(
                clientB,
                SUPPORT_REQUESTS,
                new CreateSupportRequestRequest(
                    SupportTopic.Other,
                    "Concurrent",
                    "concurrent-c-1",
                    "concurrent-support-key")));
        try
        {
            var statuses = supportRequests.Select(response => response.StatusCode).ToArray();
            Assert.Contains(HttpStatusCode.Created, statuses);
            Assert.Contains(HttpStatusCode.OK, statuses);
            var ids = await Task.WhenAll(supportRequests.Select(response =>
                ReadAsync<SupportRequestDetailResponse>(response)));
            Assert.Single(ids.Select(body => body.Id).Distinct());
        }
        finally
        {
            foreach (var response in supportRequests)
            {
                response.Dispose();
            }
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await db.Reviews.AsNoTracking().CountAsync());
        Assert.Equal(1, await db.SupportRequests.AsNoTracking().CountAsync());
    }

    [Fact(Timeout = 120_000)]
    public async Task Database_unique_indexes_enforce_review_and_support_idempotency_keys()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Outbox Index Barber");
        var customer = await app.CreateUserAsync(
            $"outbox-index-{Guid.NewGuid():N}@barbersearch.test");
        var firstBooking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddHours(-2),
            BookingStatus.Completed);
        var secondBooking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddHours(-4),
            BookingStatus.Completed);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var bookingA = await db.Bookings.SingleAsync(item => item.Id == firstBooking.Id);
        var bookingB = await db.Bookings.SingleAsync(item => item.Id == secondBooking.Id);
        var firstReview = Require(Review.Create(
            bookingA,
            customer.Id,
            5,
            "Same key",
            "same-review-key"));
        var secondReview = Require(Review.Create(
            bookingB,
            customer.Id,
            5,
            "Same key",
            "same-review-key"));

        db.Reviews.Add(firstReview);
        await db.SaveChangesAsync();
        db.Reviews.Add(secondReview);
        var reviewException = await Record.ExceptionAsync(() => db.SaveChangesAsync());
        var reviewPostgres = Assert.IsType<PostgresException>(
            reviewException is DbUpdateException { InnerException: PostgresException inner }
                ? inner
                : reviewException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, reviewPostgres.SqlState);
        Assert.Equal(
            "ux_reviews_user_id_idempotency_key",
            reviewPostgres.ConstraintName);

        db.ChangeTracker.Clear();

        var now = DateTimeOffset.UtcNow;
        var firstRequest = Require(SupportRequest.Create(
            customer.Id,
            SupportTopic.Other,
            "First",
            "c-index-1",
            now,
            "same-support-key"));
        var secondRequest = Require(SupportRequest.Create(
            customer.Id,
            SupportTopic.Other,
            "Second",
            "c-index-2",
            now,
            "same-support-key"));
        Require(firstRequest.Close(now.AddMinutes(1)));
        Require(secondRequest.Close(now.AddMinutes(2)));

        db.SupportRequests.Add(firstRequest);
        await db.SaveChangesAsync();
        db.SupportRequests.Add(secondRequest);
        var supportException = await Record.ExceptionAsync(() => db.SaveChangesAsync());
        var supportPostgres = Assert.IsType<PostgresException>(
            supportException is DbUpdateException { InnerException: PostgresException innerSupport }
                ? innerSupport
                : supportException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, supportPostgres.SqlState);
        Assert.Equal(
            "ux_support_requests_user_id_idempotency_key",
            supportPostgres.ConstraintName);
    }

    private static HttpClient CreateBearerClient(TestApp app, string accessToken)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", accessToken);

        return client;
    }

    private static DateTimeOffset FutureStart(int days, int hours)
        => new(DateTime.UtcNow.Date.AddDays(days).AddHours(hours), TimeSpan.Zero);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var value = JsonSerializer.Deserialize<T>(body, JsonOptions);

        Assert.NotNull(value);

        return value;
    }

    private static T Require<T>(Result<T, Failure> result)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException(string.Join(
                "; ",
                result.Error.Errors.Select(error => $"{error.Code}: {error.Message}")));
        }

        return result.Value;
    }

    private static UnitResult<Failure> Require(UnitResult<Failure> result)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException(string.Join(
                "; ",
                result.Error.Errors.Select(error => $"{error.Code}: {error.Message}")));
        }

        return result;
    }
}
