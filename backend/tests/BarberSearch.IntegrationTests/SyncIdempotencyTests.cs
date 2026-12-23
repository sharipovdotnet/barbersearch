using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BarberSearch.Application.Sync;
using BarberSearch.Contracts.Bookings.CancelBooking;
using BarberSearch.Contracts.Reviews.UpdateReview;
using BarberSearch.Contracts.Sync;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.UpdateUserProfile;
using BarberSearch.Domain.Bookings;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Повторы после потерянного ответа: идемпотентный no-op без ложного конфликта и без
/// второго tombstone, повтор удаления, отмена с тем же ключом и гонка двух запросов.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class SyncIdempotencyTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresFixture _database;

    public SyncIdempotencyTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task ReviewUpdate_RepeatedWithOldVersion_DoesNotConflictOrBumpVersion()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Idempotent Review Barber");
        var customer = await app.CreateUserAsync($"idempotent-review-{Guid.NewGuid():N}@barbersearch.test");
        var reviewId = await data.CreateReviewAsync(barber, customer.Id, 4, published: false);
        await app.AuthenticateAsync(customer.Email.Value);

        var version = await ReadReviewVersionAsync(app, reviewId);

        using (var first = await app.Client.PutAsJsonAsync(
                   $"api/v1/reviews/{reviewId}",
                   new UpdateReviewRequest(5, "Repeatable", version)))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        var afterFirst = await ReadReviewVersionAsync(app, reviewId);

        using (var repeat = await app.Client.PutAsJsonAsync(
                   $"api/v1/reviews/{reviewId}",
                   new UpdateReviewRequest(5, "Repeatable", version)))
        {
            Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
            var body = await repeat.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal(afterFirst, body.GetProperty("updatedAt").GetDateTimeOffset());
        }

        Assert.Equal(afterFirst, await ReadReviewVersionAsync(app, reviewId));
        var (rating, text) = await ReadReviewAsync(app, reviewId);
        Assert.Equal(5, rating);
        Assert.Equal("Repeatable", text);
    }

    [Fact(Timeout = 180_000)]
    public async Task ReviewDelete_RepeatedRemoveAndRepeatedPage_AreIdempotent()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Idempotent Delete Barber");
        var customer = await app.CreateUserAsync($"idempotent-delete-{Guid.NewGuid():N}@barbersearch.test");
        var reviewId = await data.CreateReviewAsync(barber, customer.Id, 4, published: false);
        await app.AuthenticateAsync(customer.Email.Value);

        string cursor;
        using (var full = await app.Client.GetAsync("api/v1/sync/reviews"))
        {
            var body = await ReadAsync<SyncPageResponse<BarberSearch.Contracts.Reviews.GetMyReviews.MyReviewResponse>>(full);
            cursor = body.NextCursor!;
        }

        var version = await ReadReviewVersionAsync(app, reviewId);
        using (var deleted = await app.Client.DeleteAsync(
                   $"api/v1/reviews/{reviewId}?expectedUpdatedAt={Uri.EscapeDataString(version.ToString("O"))}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        using (var repeated = await app.Client.DeleteAsync(
                   $"api/v1/reviews/{reviewId}?expectedUpdatedAt={Uri.EscapeDataString(version.ToString("O"))}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, repeated.StatusCode);
        }

        Assert.Equal(1, await CountReviewTombstonesAsync(app, customer.Id, reviewId));

        SyncPageResponse<BarberSearch.Contracts.Reviews.GetMyReviews.MyReviewResponse> firstPage;
        using (var incremental = await app.Client.GetAsync(
                   $"api/v1/sync/reviews?cursor={Uri.EscapeDataString(cursor)}"))
        {
            firstPage = await ReadAsync<SyncPageResponse<BarberSearch.Contracts.Reviews.GetMyReviews.MyReviewResponse>>(incremental);
        }

        var tombstone = Assert.Single(firstPage.Items);
        Assert.Equal(reviewId, tombstone.Id);
        Assert.NotNull(tombstone.DeletedAt);
        Assert.Null(tombstone.Data);
        Assert.NotNull(firstPage.NextCursor);

        // Повтор той же страницы с тем же курсором безопасен: та же tombstone, не дубль.
        using (var repeatedPage = await app.Client.GetAsync(
                   $"api/v1/sync/reviews?cursor={Uri.EscapeDataString(cursor)}"))
        {
            var body = await ReadAsync<SyncPageResponse<BarberSearch.Contracts.Reviews.GetMyReviews.MyReviewResponse>>(repeatedPage);
            var repeatedTombstone = Assert.Single(body.Items);
            Assert.Equal(reviewId, repeatedTombstone.Id);
            Assert.Equal(tombstone.DeletedAt, repeatedTombstone.DeletedAt);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task BookingCancel_SameKeyRepeat_Returns204AndKeepsKey()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Idempotent Cancel Barber");
        var customer = await app.CreateUserAsync($"idempotent-cancel-{Guid.NewGuid():N}@barbersearch.test");
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddDays(2),
            BookingStatus.Pending);
        await app.AuthenticateAsync(customer.Email.Value);

        using (var first = await TestApp.PostJsonAsync(
                   app.Client,
                   $"api/v1/bookings/{booking.Id}/cancellation",
                   new CancelBookingRequest(null, "same-key")))
        {
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        }

        using (var repeat = await TestApp.PostJsonAsync(
                   app.Client,
                   $"api/v1/bookings/{booking.Id}/cancellation",
                   new CancelBookingRequest(null, "same-key")))
        {
            Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        }

        using (var otherKey = await TestApp.PostJsonAsync(
                   app.Client,
                   $"api/v1/bookings/{booking.Id}/cancellation",
                   new CancelBookingRequest(null, "different-key")))
        {
            Assert.Equal(HttpStatusCode.Conflict, otherKey.StatusCode);
            var text = await otherKey.Content.ReadAsStringAsync();
            Assert.Contains("booking.cancel.invalidStatus", text, StringComparison.Ordinal);
            Assert.Contains("\"current\"", text, StringComparison.Ordinal);
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stored = await db.Bookings.AsNoTracking().SingleAsync(item => item.Id == booking.Id);
        Assert.Equal(BookingStatus.Cancelled, stored.Status);
        Assert.Equal("same-key", stored.CancellationIdempotencyKey);
    }

    [Fact(Timeout = 180_000)]
    public async Task ProfileUpdate_RepeatedWithOldVersion_DoesNotConflictOrBumpVersion()
    {
        await using var app = await TestApp.StartAsync(_database);
        var customer = await app.CreateUserAsync($"idempotent-profile-{Guid.NewGuid():N}@barbersearch.test");
        await app.AuthenticateAsync(customer.Email.Value);

        var version = await ReadUserVersionAsync(app, customer.Id);

        using (var first = await app.Client.PutAsJsonAsync(
                   $"api/v1/users/{customer.Id}/profile",
                   new UpdateUserProfileRequest("Repeatable", "Profile", "+79991234567", null, version)))
        {
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        }

        var afterFirst = await ReadUserVersionAsync(app, customer.Id);

        using (var repeat = await app.Client.PutAsJsonAsync(
                   $"api/v1/users/{customer.Id}/profile",
                   new UpdateUserProfileRequest("Repeatable", "Profile", "+79991234567", null, version)))
        {
            Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        }

        Assert.Equal(afterFirst, await ReadUserVersionAsync(app, customer.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task FavoriteRemove_Repeated_KeepsSingleTombstone()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Idempotent Favorite Barber");
        var customer = await app.CreateUserAsync($"idempotent-favorite-{Guid.NewGuid():N}@barbersearch.test");
        await app.AuthenticateAsync(customer.Email.Value);

        using (var add = await app.Client.PostAsync(
                   $"api/v1/users/{customer.Id}/favorites/{barber.Profile.Id}",
                   null))
        {
            Assert.Equal(HttpStatusCode.NoContent, add.StatusCode);
        }

        string cursor;
        using (var full = await app.Client.GetAsync("api/v1/sync/favorites"))
        {
            var body = await ReadAsync<SyncPageResponse<FavoriteBarberResponse>>(full);
            cursor = body.NextCursor!;
        }

        using (var remove = await app.Client.DeleteAsync(
                   $"api/v1/users/{customer.Id}/favorites/{barber.Profile.Id}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
        }

        using (var repeated = await app.Client.DeleteAsync(
                   $"api/v1/users/{customer.Id}/favorites/{barber.Profile.Id}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, repeated.StatusCode);
        }

        using (var page = await app.Client.GetAsync(
                   $"api/v1/sync/favorites?cursor={Uri.EscapeDataString(cursor)}"))
        {
            var body = await ReadAsync<SyncPageResponse<FavoriteBarberResponse>>(page);
            var tombstone = Assert.Single(body.Items);
            Assert.Equal(barber.Profile.Id, tombstone.Id);
            Assert.NotNull(tombstone.DeletedAt);
            Assert.Null(tombstone.Data);
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(
            1,
            await db.SyncTombstones.AsNoTracking().CountAsync(tombstone =>
                tombstone.UserId == customer.Id
                && tombstone.Resource == SyncResources.Tombstoned.Favorites
                && tombstone.EntityId == barber.Profile.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task ReviewUpdate_ConcurrentWithSameVersion_OneWinsAndOtherGets409WithCurrent()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Race Review Barber");
        var customer = await app.CreateUserAsync($"race-review-{Guid.NewGuid():N}@barbersearch.test");
        var reviewId = await data.CreateReviewAsync(barber, customer.Id, 4, published: false);
        await app.AuthenticateAsync(customer.Email.Value);

        var version = await ReadReviewVersionAsync(app, reviewId);

        using var firstClient = app.CreateClient();
        using var secondClient = app.CreateClient();
        await AuthenticateClientAsync(app, firstClient, customer.Email.Value);
        await AuthenticateClientAsync(app, secondClient, customer.Email.Value);

        var firstTask = firstClient.PutAsJsonAsync(
            $"api/v1/reviews/{reviewId}",
            new UpdateReviewRequest(5, "First writer", version));
        var secondTask = secondClient.PutAsJsonAsync(
            $"api/v1/reviews/{reviewId}",
            new UpdateReviewRequest(3, "Second writer", version));

        var responses = await Task.WhenAll(firstTask, secondTask);
        using var first = responses[0];
        using var second = responses[1];

        var statuses = new[] { first.StatusCode, second.StatusCode };
        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.OK));
        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.Conflict));

        var conflict = first.StatusCode == HttpStatusCode.Conflict ? first : second;
        var root = await ReadJsonAsync(conflict);
        Assert.Contains(
            root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
            code => code == "review.update.concurrencyConflict");

        var (winnerText, storedVersion) = await ReadReviewStateAsync(app, reviewId);
        var current = root.GetProperty("current");
        Assert.Equal("reviews", current.GetProperty("resource").GetString());
        Assert.Equal(reviewId, current.GetProperty("id").GetGuid());
        Assert.Equal(storedVersion, current.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(winnerText, current.GetProperty("data").GetProperty("text").GetString());
        Assert.True(winnerText is "First writer" or "Second writer");
    }

    private static async Task AuthenticateClientAsync(TestApp app, HttpClient client, string email)
    {
        var tokens = await app.LoginAsync(email);
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tokens.AccessToken);
    }

    private static async Task<DateTimeOffset> ReadReviewVersionAsync(TestApp app, Guid reviewId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.Reviews
            .AsNoTracking()
            .Where(review => review.Id == reviewId)
            .Select(review => review.UpdatedAt)
            .SingleAsync();
    }

    private static async Task<(int Rating, string? Text)> ReadReviewAsync(TestApp app, Guid reviewId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var review = await db.Reviews.AsNoTracking().SingleAsync(item => item.Id == reviewId);

        return (review.Rating, review.Text);
    }

    private static async Task<(string? Text, DateTimeOffset UpdatedAt)> ReadReviewStateAsync(
        TestApp app,
        Guid reviewId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var review = await db.Reviews.AsNoTracking().SingleAsync(item => item.Id == reviewId);

        return (review.Text, review.UpdatedAt);
    }

    private static async Task<DateTimeOffset> ReadUserVersionAsync(TestApp app, Guid userId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.Users
            .AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => user.UpdatedAt)
            .SingleAsync();
    }

    private static async Task<int> CountReviewTombstonesAsync(
        TestApp app,
        Guid userId,
        Guid reviewId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.SyncTombstones.AsNoTracking().CountAsync(tombstone =>
            tombstone.UserId == userId
            && tombstone.Resource == SyncResources.Tombstoned.Reviews
            && tombstone.EntityId == reviewId);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<T>(JsonOptions);
        Assert.NotNull(body);

        return body!;
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);

        return document.RootElement.Clone();
    }
}
