using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BarberSearch.Contracts.Bookings.CancelBooking;
using BarberSearch.Contracts.Reviews.UpdateReview;
using BarberSearch.Contracts.Users.UpdateUserProfile;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Условные записи и <c>409 current</c> на реальной PostgreSQL: правка/удаление отзыва,
/// правка профиля и отмена брони; старые запросы без версии продолжают работать,
/// а <c>current</c> не раскрывает чужие сущности.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class SyncConflictTests
{
    private static readonly JsonSerializerOptions ApiJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresFixture _database;

    public SyncConflictTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task ReviewUpdate_WithStaleVersion_Returns409WithCurrent()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Conflict Update Barber");
        var customer = await app.CreateUserAsync($"conflict-update-{Guid.NewGuid():N}@barbersearch.test");
        var reviewId = await data.CreateReviewAsync(barber, customer.Id, 4, published: false);

        await app.AuthenticateAsync(customer.Email.Value);

        var version = await ReadReviewVersionAsync(app, reviewId);

        using (var otherDevice = await app.Client.PutAsJsonAsync(
                   $"api/v1/reviews/{reviewId}",
                   new UpdateReviewRequest(4, "From other device", version)))
        {
            Assert.Equal(HttpStatusCode.OK, otherDevice.StatusCode);
        }

        var currentVersion = await ReadReviewVersionAsync(app, reviewId);
        Assert.True(currentVersion > version);

        using (var stale = await app.Client.PutAsJsonAsync(
                   $"api/v1/reviews/{reviewId}",
                   new UpdateReviewRequest(5, "Stale edit", version)))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            var root = await ReadJsonAsync(stale);
            Assert.Equal(409, root.GetProperty("status").GetInt32());
            Assert.Contains(
                root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
                code => code == "review.update.concurrencyConflict");

            var current = root.GetProperty("current");
            Assert.Equal("reviews", current.GetProperty("resource").GetString());
            Assert.Equal(reviewId, current.GetProperty("id").GetGuid());
            Assert.Equal(currentVersion, current.GetProperty("updatedAt").GetDateTimeOffset());
            Assert.Equal("From other device", current.GetProperty("data").GetProperty("text").GetString());
            Assert.Equal(4, current.GetProperty("data").GetProperty("rating").GetInt32());
        }

        var (rating, text) = await ReadReviewAsync(app, reviewId);
        Assert.Equal(4, rating);
        Assert.Equal("From other device", text);
    }

    [Fact(Timeout = 180_000)]
    public async Task ReviewUpdate_WithStaleVersion_WhenStateAlreadySame_ReturnsSuccessWithoutWrite()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Conflict Noop Barber");
        var customer = await app.CreateUserAsync($"conflict-noop-{Guid.NewGuid():N}@barbersearch.test");
        var reviewId = await data.CreateReviewAsync(barber, customer.Id, 4, published: false);

        await app.AuthenticateAsync(customer.Email.Value);

        var version = await ReadReviewVersionAsync(app, reviewId);
        using (var first = await app.Client.PutAsJsonAsync(
                   $"api/v1/reviews/{reviewId}",
                   new UpdateReviewRequest(5, "Same state", version)))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        var currentVersion = await ReadReviewVersionAsync(app, reviewId);

        using (var repeat = await app.Client.PutAsJsonAsync(
                   $"api/v1/reviews/{reviewId}",
                   new UpdateReviewRequest(5, "  Same state  ", version)))
        {
            Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
            var body = await repeat.Content.ReadFromJsonAsync<JsonElement>(ApiJson);
            Assert.Equal(currentVersion, body.GetProperty("updatedAt").GetDateTimeOffset());
            Assert.False(body.GetProperty("isPublished").GetBoolean());
        }

        Assert.Equal(currentVersion, await ReadReviewVersionAsync(app, reviewId));
    }

    [Fact(Timeout = 180_000)]
    public async Task ReviewUpdate_WithoutExpectedUpdatedAt_KeepsLegacyBehavior()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Conflict Legacy Barber");
        var customer = await app.CreateUserAsync($"conflict-legacy-{Guid.NewGuid():N}@barbersearch.test");
        var reviewId = await data.CreateReviewAsync(barber, customer.Id, 4, published: false);

        await app.AuthenticateAsync(customer.Email.Value);
        await UpdateReviewAsync(app, reviewId, 4, "Other device");

        // Веб-клиент шлёт тело без нового поля — запрос должен работать как раньше.
        using var content = new StringContent(
            """{"rating":3,"text":"Legacy edit"}""",
            Encoding.UTF8,
            "application/json");
        using var legacy = await app.Client.PutAsync($"api/v1/reviews/{reviewId}", content);

        Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);
        var (_, text) = await ReadReviewAsync(app, reviewId);
        Assert.Equal("Legacy edit", text);
    }

    [Fact(Timeout = 180_000)]
    public async Task ReviewDelete_WithStaleVersion_Returns409WithCurrent()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Conflict Delete Barber");
        var customer = await app.CreateUserAsync($"conflict-delete-{Guid.NewGuid():N}@barbersearch.test");
        var reviewId = await data.CreateReviewAsync(barber, customer.Id, 4, published: false);

        await app.AuthenticateAsync(customer.Email.Value);

        var version = await ReadReviewVersionAsync(app, reviewId);
        await UpdateReviewAsync(app, reviewId, 5, "Changed elsewhere");
        var currentVersion = await ReadReviewVersionAsync(app, reviewId);

        using (var stale = await app.Client.DeleteAsync(
                   $"api/v1/reviews/{reviewId}?expectedUpdatedAt={Uri.EscapeDataString(version.ToString("O"))}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            var root = await ReadJsonAsync(stale);
            Assert.Contains(
                root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
                code => code == "review.delete.concurrencyConflict");
            var current = root.GetProperty("current");
            Assert.Equal("reviews", current.GetProperty("resource").GetString());
            Assert.Equal(reviewId, current.GetProperty("id").GetGuid());
            Assert.Equal(currentVersion, current.GetProperty("updatedAt").GetDateTimeOffset());
            Assert.Equal("Changed elsewhere", current.GetProperty("data").GetProperty("text").GetString());
        }

        Assert.True(await ReviewExistsAsync(app, reviewId));

        using (var deleted = await app.Client.DeleteAsync(
                   $"api/v1/reviews/{reviewId}?expectedUpdatedAt={Uri.EscapeDataString(currentVersion.ToString("O"))}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        Assert.False(await ReviewExistsAsync(app, reviewId));
    }

    [Fact(Timeout = 180_000)]
    public async Task ReviewDelete_WithoutQueryAndForMissingReview_KeepsLegacyResponses()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Delete Legacy Barber");
        var customer = await app.CreateUserAsync($"delete-legacy-{Guid.NewGuid():N}@barbersearch.test");
        var reviewId = await data.CreateReviewAsync(barber, customer.Id, 4, published: false);

        await app.AuthenticateAsync(customer.Email.Value);

        using (var deleted = await app.Client.DeleteAsync($"api/v1/reviews/{reviewId}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        using (var missing = await app.Client.DeleteAsync(
                   $"api/v1/reviews/{Guid.CreateVersion7()}?expectedUpdatedAt={Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"))}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.DoesNotContain(
                "\"current\"",
                await missing.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task ReviewDelete_ForForeignReview_Returns403WithoutCurrent()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Delete Foreign Barber");
        var author = await app.CreateUserAsync($"delete-foreign-a-{Guid.NewGuid():N}@barbersearch.test");
        var stranger = await app.CreateUserAsync($"delete-foreign-b-{Guid.NewGuid():N}@barbersearch.test");
        var reviewId = await data.CreateReviewAsync(barber, author.Id, 4, published: false);

        await app.AuthenticateAsync(stranger.Email.Value);

        using var forbidden = await app.Client.DeleteAsync(
            $"api/v1/reviews/{reviewId}?expectedUpdatedAt={Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"))}");

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.DoesNotContain(
            "\"current\"",
            await forbidden.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
        Assert.True(await ReviewExistsAsync(app, reviewId));
    }

    [Fact(Timeout = 180_000)]
    public async Task ProfileUpdate_WithStaleVersion_Returns409WithCurrent()
    {
        await using var app = await TestApp.StartAsync(_database);
        var customer = await app.CreateUserAsync($"conflict-profile-{Guid.NewGuid():N}@barbersearch.test");
        await app.AuthenticateAsync(customer.Email.Value);

        var version = await ReadUserVersionAsync(app, customer.Id);

        using (var otherDevice = await app.Client.PutAsJsonAsync(
                   $"api/v1/users/{customer.Id}/profile",
                   new UpdateUserProfileRequest("Changed", "Elsewhere", null, null, version)))
        {
            Assert.Equal(HttpStatusCode.NoContent, otherDevice.StatusCode);
        }

        var currentVersion = await ReadUserVersionAsync(app, customer.Id);

        using (var stale = await app.Client.PutAsJsonAsync(
                   $"api/v1/users/{customer.Id}/profile",
                   new UpdateUserProfileRequest("Stale", "Edit", null, null, version)))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            var root = await ReadJsonAsync(stale);
            Assert.Contains(
                root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
                code => code == "user.update.concurrencyConflict");

            var current = root.GetProperty("current");
            Assert.Equal("profile", current.GetProperty("resource").GetString());
            Assert.Equal(customer.Id, current.GetProperty("id").GetGuid());
            Assert.Equal(currentVersion, current.GetProperty("updatedAt").GetDateTimeOffset());
            Assert.Equal("Changed", current.GetProperty("data").GetProperty("firstName").GetString());
            Assert.Equal("Elsewhere", current.GetProperty("data").GetProperty("lastName").GetString());
        }

        var (firstName, lastName) = await ReadUserNameAsync(app, customer.Id);
        Assert.Equal("Changed", firstName);
        Assert.Equal("Elsewhere", lastName);
    }

    [Fact(Timeout = 180_000)]
    public async Task ProfileUpdate_WithStaleVersion_SameState_Returns204WithoutWrite()
    {
        await using var app = await TestApp.StartAsync(_database);
        var customer = await app.CreateUserAsync($"conflict-profile-noop-{Guid.NewGuid():N}@barbersearch.test");
        await app.AuthenticateAsync(customer.Email.Value);

        var version = await ReadUserVersionAsync(app, customer.Id);
        using (var first = await app.Client.PutAsJsonAsync(
                   $"api/v1/users/{customer.Id}/profile",
                   new UpdateUserProfileRequest("Same", "State", "+79991234567", null, version)))
        {
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        }

        var currentVersion = await ReadUserVersionAsync(app, customer.Id);

        // Другая запись телефона и пробелы — та же нормализация, что у домена: ложного 409 нет.
        using (var repeat = await app.Client.PutAsJsonAsync(
                   $"api/v1/users/{customer.Id}/profile",
                   new UpdateUserProfileRequest("Same", "State", "8 999 123-45-67", null, version)))
        {
            Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        }

        Assert.Equal(currentVersion, await ReadUserVersionAsync(app, customer.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task ProfileUpdate_WithoutExpectedUpdatedAt_KeepsLegacyBehavior()
    {
        await using var app = await TestApp.StartAsync(_database);
        var customer = await app.CreateUserAsync($"conflict-profile-legacy-{Guid.NewGuid():N}@barbersearch.test");
        await app.AuthenticateAsync(customer.Email.Value);

        using var content = new StringContent(
            """{"firstName":"Legacy","lastName":"Client","phoneNumber":null,"avatarUrl":null}""",
            Encoding.UTF8,
            "application/json");
        using var legacy = await app.Client.PutAsync(
            $"api/v1/users/{customer.Id}/profile",
            content);

        Assert.Equal(HttpStatusCode.NoContent, legacy.StatusCode);
        var (firstName, _) = await ReadUserNameAsync(app, customer.Id);
        Assert.Equal("Legacy", firstName);
    }

    [Fact(Timeout = 180_000)]
    public async Task ProfileUpdate_ByAdmin_ForOtherUser_ConflictHasNoCurrent()
    {
        await using var app = await TestApp.StartAsync(_database);
        var admin = await app.CreateUserAsync(
            $"conflict-admin-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Admin);
        var customer = await app.CreateUserAsync($"conflict-admin-target-{Guid.NewGuid():N}@barbersearch.test");
        await app.AuthenticateAsync(admin.Email.Value);

        var version = await ReadUserVersionAsync(app, customer.Id);
        using (var first = await app.Client.PutAsJsonAsync(
                   $"api/v1/users/{customer.Id}/profile",
                   new UpdateUserProfileRequest("AdminChanged", "User", null, null, version)))
        {
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        }

        using (var stale = await app.Client.PutAsJsonAsync(
                   $"api/v1/users/{customer.Id}/profile",
                   new UpdateUserProfileRequest("AdminStale", "User", null, null, version)))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            var text = await stale.Content.ReadAsStringAsync();
            Assert.Contains("user.update.concurrencyConflict", text, StringComparison.Ordinal);
            // Чужой профиль администратору не прикладывается: current — профиль вызывающего.
            Assert.DoesNotContain("\"current\"", text, StringComparison.Ordinal);
        }

        Assert.Equal("AdminChanged", (await ReadUserNameAsync(app, customer.Id)).FirstName);
    }

    [Fact(Timeout = 180_000)]
    public async Task BookingCancel_InvalidStatus_Returns409WithCurrent()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Conflict Cancel Barber");
        var customer = await app.CreateUserAsync($"conflict-cancel-{Guid.NewGuid():N}@barbersearch.test");
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddDays(3),
            BookingStatus.Pending);

        await app.AuthenticateAsync(customer.Email.Value);

        using (var first = await TestApp.PostJsonAsync(
                   app.Client,
                   $"api/v1/bookings/{booking.Id}/cancellation",
                   new CancelBookingRequest(null, "cancel-key")))
        {
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        }

        var currentVersion = await ReadBookingVersionAsync(app, booking.Id);

        using (var stale = await TestApp.PostJsonAsync(
                   app.Client,
                   $"api/v1/bookings/{booking.Id}/cancellation",
                   new CancelBookingRequest(null, "another-key")))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            var root = await ReadJsonAsync(stale);
            Assert.Contains(
                root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
                code => code == "booking.cancel.invalidStatus");

            var current = root.GetProperty("current");
            Assert.Equal("bookings", current.GetProperty("resource").GetString());
            Assert.Equal(booking.Id, current.GetProperty("id").GetGuid());
            Assert.Equal(currentVersion, current.GetProperty("updatedAt").GetDateTimeOffset());
            Assert.Equal(
                BookingStatus.Cancelled.ToString(),
                current.GetProperty("data").GetProperty("status").GetString());
        }

        // Тот же ключ идемпотентности — прежний успех без current.
        using (var repeat = await TestApp.PostJsonAsync(
                   app.Client,
                   $"api/v1/bookings/{booking.Id}/cancellation",
                   new CancelBookingRequest(null, "cancel-key")))
        {
            Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task BookingCancel_ForMissingOrForeignBooking_Returns404Or403WithoutCurrent()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Cancel Foreign Barber");
        var owner = await app.CreateUserAsync($"cancel-owner-{Guid.NewGuid():N}@barbersearch.test");
        var stranger = await app.CreateUserAsync($"cancel-stranger-{Guid.NewGuid():N}@barbersearch.test");
        var booking = await data.CreateBookingAsync(
            barber,
            owner.Id,
            DateTimeOffset.UtcNow.AddDays(4),
            BookingStatus.Pending);

        await app.AuthenticateAsync(stranger.Email.Value);

        using (var foreign = await TestApp.PostJsonAsync(
                   app.Client,
                   $"api/v1/bookings/{booking.Id}/cancellation",
                   new CancelBookingRequest(null)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
            Assert.DoesNotContain(
                "\"current\"",
                await foreign.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var missing = await TestApp.PostJsonAsync(
                   app.Client,
                   $"api/v1/bookings/{Guid.CreateVersion7()}/cancellation",
                   new CancelBookingRequest(null)))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.DoesNotContain(
                "\"current\"",
                await missing.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task BookingCancel_ByBarber_ForCompletedBooking_Returns409WithCurrent()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Cancel Completed Barber");
        var customer = await app.CreateUserAsync($"cancel-completed-{Guid.NewGuid():N}@barbersearch.test");
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddDays(-2),
            BookingStatus.Completed);

        await app.AuthenticateAsync(barber.User.Email.Value);

        using var conflict = await TestApp.PostJsonAsync(
            app.Client,
            $"api/v1/bookings/{booking.Id}/cancellation",
            new CancelBookingRequest("Late cancel"));

        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var root = await ReadJsonAsync(conflict);
        Assert.Contains(
            root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
            code => code == "booking.cancel.invalidStatus");
        var current = root.GetProperty("current");
        Assert.Equal("bookings", current.GetProperty("resource").GetString());
        Assert.Equal(booking.Id, current.GetProperty("id").GetGuid());
        Assert.Equal(
            BookingStatus.Completed.ToString(),
            current.GetProperty("data").GetProperty("status").GetString());
    }

    private static async Task UpdateReviewAsync(
        TestApp app,
        Guid reviewId,
        int rating,
        string text)
    {
        using var response = await app.Client.PutAsJsonAsync(
            $"api/v1/reviews/{reviewId}",
            new UpdateReviewRequest(rating, text));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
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

        var review = await db.Reviews
            .AsNoTracking()
            .SingleAsync(candidate => candidate.Id == reviewId);

        return (review.Rating, review.Text);
    }

    private static async Task<bool> ReviewExistsAsync(TestApp app, Guid reviewId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.Reviews.AsNoTracking().AnyAsync(review => review.Id == reviewId);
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

    private static async Task<(string FirstName, string LastName)> ReadUserNameAsync(
        TestApp app,
        Guid userId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var user = await db.Users
            .AsNoTracking()
            .SingleAsync(candidate => candidate.Id == userId);

        return (user.FirstName, user.LastName);
    }

    private static async Task<DateTimeOffset> ReadBookingVersionAsync(TestApp app, Guid bookingId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.Bookings
            .AsNoTracking()
            .Where(booking => booking.Id == bookingId)
            .Select(booking => booking.UpdatedAt)
            .SingleAsync();
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);

        return document.RootElement.Clone();
    }
}
