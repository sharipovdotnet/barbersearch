using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BarberSearch.Application.Sync;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Sync;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Delta-эндпоинт на реальной PostgreSQL: пять ресурсов, полная и инкрементальная выдача,
/// keyset-пагинация, tombstone, смена <c>updated_at</c>, курсоры, владелец, эпоха и ошибки.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class SyncEndpointTests
{
    private const string SYNC = "api/v1/sync";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresFixture _database;

    public SyncEndpointTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task Full_and_incremental_bookings_are_paginated_in_updated_at_order()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Sync Bookings Barber");
        var customer = await app.CreateUserAsync($"sync-bookings-{Guid.NewGuid():N}@barbersearch.test");
        var other = await app.CreateUserAsync($"sync-bookings-other-{Guid.NewGuid():N}@barbersearch.test");

        var first = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddDays(1),
            BookingStatus.Pending);
        var second = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddDays(2),
            BookingStatus.Pending);
        var foreign = await data.CreateBookingAsync(
            barber,
            other.Id,
            DateTimeOffset.UtcNow.AddDays(3),
            BookingStatus.Pending);

        await app.AuthenticateAsync(customer.Email.Value);

        using (var page = await app.Client.GetAsync($"{SYNC}/bookings?limit=1"))
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            var body = await ReadAsync<SyncPageResponse<BookingResponse>>(page);
            var item = Assert.Single(body.Items);
            Assert.Equal(first.Id, item.Id);
            Assert.NotNull(item.UpdatedAt);
            Assert.Null(item.DeletedAt);
            Assert.NotNull(item.Data);
            Assert.Equal(first.Id, item.Data.Id);
            Assert.True(body.HasMore);
            Assert.NotNull(body.NextCursor);

            using var next = await app.Client.GetAsync(
                $"{SYNC}/bookings?limit=1&cursor={Uri.EscapeDataString(body.NextCursor!)}");
            Assert.Equal(HttpStatusCode.OK, next.StatusCode);
            var secondPage = await ReadAsync<SyncPageResponse<BookingResponse>>(next);
            var secondItem = Assert.Single(secondPage.Items);
            Assert.Equal(second.Id, secondItem.Id);
            Assert.False(secondPage.HasMore);
            // Курсор остаётся и без продолжения: клиент сохраняет позицию.
            Assert.NotNull(secondPage.NextCursor);

            // Повтор страницы с тем же курсором безопасен и возвращает те же строки.
            using var repeated = await app.Client.GetAsync(
                $"{SYNC}/bookings?limit=1&cursor={Uri.EscapeDataString(body.NextCursor!)}");
            var repeatedPage = await ReadAsync<SyncPageResponse<BookingResponse>>(repeated);
            Assert.Equal(second.Id, Assert.Single(repeatedPage.Items).Id);

            using var incremental = await app.Client.GetAsync(
                $"{SYNC}/bookings?cursor={Uri.EscapeDataString(secondPage.NextCursor!)}");
            var empty = await ReadAsync<SyncPageResponse<BookingResponse>>(incremental);
            Assert.Empty(empty.Items);
            Assert.False(empty.HasMore);
            Assert.Null(empty.NextCursor);
            Assert.DoesNotContain(empty.Items, row => row.Id == foreign.Id);
        }

        // Подтверждение барбером двигает updated_at: инкремент видит бронь снова.
        string cursorBeforeConfirm;
        using (var fresh = await app.Client.GetAsync($"{SYNC}/bookings?limit=10"))
        {
            var body = await ReadAsync<SyncPageResponse<BookingResponse>>(fresh);
            Assert.Equal(2, body.Items.Count);
            Assert.NotNull(body.NextCursor);
            cursorBeforeConfirm = body.NextCursor!;
        }

        await app.AuthenticateAsync(barber.User.Email.Value);
        using (var confirm = await app.Client.PostAsync(
                   $"api/v1/bookings/{first.Id}/confirmation",
                   null))
        {
            Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);
        }

        await app.AuthenticateAsync(customer.Email.Value);
        using (var beforeChange = await app.Client.GetAsync($"{SYNC}/bookings?limit=10"))
        {
            var body = await ReadAsync<SyncPageResponse<BookingResponse>>(beforeChange);

            using var incremental = await app.Client.GetAsync(
                $"{SYNC}/bookings?cursor={Uri.EscapeDataString(cursorBeforeConfirm)}");
            var changed = await ReadAsync<SyncPageResponse<BookingResponse>>(incremental);
            var row = Assert.Single(changed.Items);
            Assert.Equal(first.Id, row.Id);
            Assert.Equal(BookingStatus.Confirmed, row.Data!.Status);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Favorites_full_and_incremental_include_tombstone_only_with_cursor_and_readd_clears_it()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Sync Favorites Barber");
        var customer = await app.CreateUserAsync($"sync-favorites-{Guid.NewGuid():N}@barbersearch.test");

        await app.AuthenticateAsync(customer.Email.Value);

        using (var add = await app.Client.PostAsync(
                   $"api/v1/users/{customer.Id}/favorites/{barber.Profile.Id}",
                   null))
        {
            Assert.Equal(HttpStatusCode.NoContent, add.StatusCode);
        }

        string cursorAfterAdd;
        using (var full = await app.Client.GetAsync($"{SYNC}/favorites"))
        {
            Assert.Equal(HttpStatusCode.OK, full.StatusCode);
            var body = await ReadAsync<SyncPageResponse<FavoriteBarberResponse>>(full);
            var item = Assert.Single(body.Items);
            Assert.Equal(barber.Profile.Id, item.Id);
            Assert.NotNull(item.UpdatedAt);
            Assert.Null(item.DeletedAt);
            Assert.NotNull(item.Data);
            Assert.Equal("Sync Favorites Barber", item.Data.DisplayName);
            Assert.NotNull(body.NextCursor);
            cursorAfterAdd = body.NextCursor!;
        }

        using (var remove = await app.Client.DeleteAsync(
                   $"api/v1/users/{customer.Id}/favorites/{barber.Profile.Id}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
        }

        // Полная выдача tombstone не отдаёт: у клиента нет старого состояния для удаления.
        using (var full = await app.Client.GetAsync($"{SYNC}/favorites"))
        {
            var body = await ReadAsync<SyncPageResponse<FavoriteBarberResponse>>(full);
            Assert.Empty(body.Items);
            Assert.Null(body.NextCursor);
            Assert.False(body.HasMore);
        }

        string cursorAfterDelete;
        using (var incremental = await app.Client.GetAsync(
                   $"{SYNC}/favorites?cursor={Uri.EscapeDataString(cursorAfterAdd)}"))
        {
            var body = await ReadAsync<SyncPageResponse<FavoriteBarberResponse>>(incremental);
            var item = Assert.Single(body.Items);
            Assert.Equal(barber.Profile.Id, item.Id);
            Assert.Null(item.UpdatedAt);
            Assert.NotNull(item.DeletedAt);
            Assert.Null(item.Data);
            Assert.NotNull(body.NextCursor);
            cursorAfterDelete = body.NextCursor!;
        }

        // Повторное добавление убирает tombstone: инкремент отдаёт живую строку.
        using (var readd = await app.Client.PostAsync(
                   $"api/v1/users/{customer.Id}/favorites/{barber.Profile.Id}",
                   null))
        {
            Assert.Equal(HttpStatusCode.NoContent, readd.StatusCode);
        }

        using (var incremental = await app.Client.GetAsync(
                   $"{SYNC}/favorites?cursor={Uri.EscapeDataString(cursorAfterDelete)}"))
        {
            var body = await ReadAsync<SyncPageResponse<FavoriteBarberResponse>>(incremental);
            var item = Assert.Single(body.Items);
            Assert.Equal(barber.Profile.Id, item.Id);
            Assert.NotNull(item.UpdatedAt);
            Assert.Null(item.DeletedAt);
            Assert.NotNull(item.Data);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Reviews_track_edits_moderation_and_delete_tombstone()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Sync Reviews Barber");
        var customer = await app.CreateUserAsync($"sync-reviews-{Guid.NewGuid():N}@barbersearch.test");
        var admin = await app.CreateUserAsync(
            $"sync-reviews-admin-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Admin);

        var reviewId = await data.CreateReviewAsync(barber, customer.Id, 4, published: false);

        await app.AuthenticateAsync(customer.Email.Value);

        string cursor;
        DateTimeOffset firstVersion;
        using (var full = await app.Client.GetAsync($"{SYNC}/reviews"))
        {
            var body = await ReadAsync<SyncPageResponse<MyReviewResponse>>(full);
            var item = Assert.Single(body.Items);
            Assert.Equal(reviewId, item.Id);
            Assert.NotNull(item.UpdatedAt);
            Assert.Null(item.DeletedAt);
            Assert.NotNull(item.Data);
            Assert.Equal("Seeded review", item.Data.Text);
            Assert.False(item.Data.IsPublished);
            firstVersion = item.UpdatedAt!.Value;
            cursor = body.NextCursor!;
        }

        using (var update = await app.Client.PutAsJsonAsync(
                   $"api/v1/reviews/{reviewId}",
                   new BarberSearch.Contracts.Reviews.UpdateReview.UpdateReviewRequest(5, "Updated", firstVersion)))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        }

        using (var incremental = await app.Client.GetAsync(
                   $"{SYNC}/reviews?cursor={Uri.EscapeDataString(cursor)}"))
        {
            var body = await ReadAsync<SyncPageResponse<MyReviewResponse>>(incremental);
            var item = Assert.Single(body.Items);
            Assert.Equal(reviewId, item.Id);
            Assert.NotNull(item.UpdatedAt);
            Assert.True(item.UpdatedAt > firstVersion);
            Assert.Equal("Updated", item.Data!.Text);
            Assert.False(item.Data.IsPublished);
            cursor = body.NextCursor!;
        }

        // Публикация администратора — изменение updated_at, а не tombstone.
        await app.AuthenticateAsync(admin.Email.Value);
        using (var publish = await app.Client.PostAsync(
                   $"api/v1/reviews/{reviewId}/publication",
                   null))
        {
            Assert.Equal(HttpStatusCode.NoContent, publish.StatusCode);
        }

        await app.AuthenticateAsync(customer.Email.Value);
        using (var incremental = await app.Client.GetAsync(
                   $"{SYNC}/reviews?cursor={Uri.EscapeDataString(cursor)}"))
        {
            var body = await ReadAsync<SyncPageResponse<MyReviewResponse>>(incremental);
            var item = Assert.Single(body.Items);
            Assert.Equal(reviewId, item.Id);
            Assert.Null(item.DeletedAt);
            Assert.True(item.Data!.IsPublished);
            cursor = body.NextCursor!;
        }

        var current = await ReadCurrentReviewVersionAsync(app, reviewId);

        using (var delete = await app.Client.DeleteAsync(
                   $"api/v1/reviews/{reviewId}?expectedUpdatedAt={Uri.EscapeDataString(current.ToString("O"))}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        using (var full = await app.Client.GetAsync($"{SYNC}/reviews"))
        {
            var body = await ReadAsync<SyncPageResponse<MyReviewResponse>>(full);
            Assert.Empty(body.Items);
        }

        using (var incremental = await app.Client.GetAsync(
                   $"{SYNC}/reviews?cursor={Uri.EscapeDataString(cursor)}"))
        {
            var body = await ReadAsync<SyncPageResponse<MyReviewResponse>>(incremental);
            var item = Assert.Single(body.Items);
            Assert.Equal(reviewId, item.Id);
            Assert.Null(item.UpdatedAt);
            Assert.NotNull(item.DeletedAt);
            Assert.Null(item.Data);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Profile_sync_returns_version_and_incremental_change()
    {
        await using var app = await TestApp.StartAsync(_database);
        var customer = await app.CreateUserAsync($"sync-profile-{Guid.NewGuid():N}@barbersearch.test");
        await app.AuthenticateAsync(customer.Email.Value);

        DateTimeOffset firstVersion;
        string cursor;

        using (var full = await app.Client.GetAsync($"{SYNC}/profile"))
        {
            var body = await ReadAsync<SyncPageResponse<MyProfileResponse>>(full);
            var item = Assert.Single(body.Items);
            Assert.Equal(customer.Id, item.Id);
            Assert.NotNull(item.UpdatedAt);
            Assert.Null(item.DeletedAt);
            Assert.NotNull(item.Data);
            Assert.Equal(customer.Id, item.Data.Id);
            Assert.Equal(item.UpdatedAt, item.Data.UpdatedAt);
            firstVersion = item.UpdatedAt!.Value;
            cursor = body.NextCursor!;
        }

        using (var update = await app.Client.PutAsJsonAsync(
                   $"api/v1/users/{customer.Id}/profile",
                   new BarberSearch.Contracts.Users.UpdateUserProfile.UpdateUserProfileRequest(
                       "Синхронизированное",
                       "Имя",
                       null,
                       null)))
        {
            Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
        }

        using (var incremental = await app.Client.GetAsync(
                   $"{SYNC}/profile?cursor={Uri.EscapeDataString(cursor)}"))
        {
            var body = await ReadAsync<SyncPageResponse<MyProfileResponse>>(incremental);
            var item = Assert.Single(body.Items);
            Assert.Equal(customer.Id, item.Id);
            Assert.True(item.UpdatedAt > firstVersion);
            Assert.Equal("Синхронизированное", item.Data!.FirstName);
            Assert.Equal(item.UpdatedAt, item.Data.UpdatedAt);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Invalid_cursor_limit_and_unknown_resource_return_expected_errors()
    {
        await using var app = await TestApp.StartAsync(_database);
        var customer = await app.CreateUserAsync($"sync-errors-{Guid.NewGuid():N}@barbersearch.test");
        var other = await app.CreateUserAsync($"sync-errors-other-{Guid.NewGuid():N}@barbersearch.test");

        using (var anonymous = app.CreateClient())
        {
            using var unauthorized = await anonymous.GetAsync($"{SYNC}/bookings");
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        }

        await app.AuthenticateAsync(customer.Email.Value);

        using (var broken = await app.Client.GetAsync($"{SYNC}/bookings?cursor=broken"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);
            Assert.Contains("sync.cursor.invalid", await broken.Content.ReadAsStringAsync());
        }

        using (var limit = await app.Client.GetAsync($"{SYNC}/bookings?limit=201"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, limit.StatusCode);
            Assert.Contains("sync.limit.invalid", await limit.Content.ReadAsStringAsync());
        }

        using (var zero = await app.Client.GetAsync($"{SYNC}/bookings?limit=0"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);
        }

        using (var unknown = await app.Client.GetAsync($"{SYNC}/unknown"))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }

        var foreignCursor = SyncCursorCodec.Encode(
            1,
            other.Id,
            SyncResources.Bookings,
            DateTimeOffset.UtcNow,
            Guid.CreateVersion7());
        using (var foreign = await app.Client.GetAsync(
                   $"{SYNC}/bookings?cursor={Uri.EscapeDataString(foreignCursor)}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, foreign.StatusCode);
            var text = await foreign.Content.ReadAsStringAsync();
            Assert.Contains("sync.cursor.reset", text);
            Assert.DoesNotContain("items", text, StringComparison.OrdinalIgnoreCase);
        }

        var wrongResourceCursor = SyncCursorCodec.Encode(
            1,
            customer.Id,
            SyncResources.Reviews,
            DateTimeOffset.UtcNow,
            Guid.CreateVersion7());
        using (var wrong = await app.Client.GetAsync(
                   $"{SYNC}/bookings?cursor={Uri.EscapeDataString(wrongResourceCursor)}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
            Assert.Contains("sync.cursor.reset", await wrong.Content.ReadAsStringAsync());
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Epoch_change_resets_old_cursors()
    {
        await using var app = await TestApp.StartAsync(
            _database,
            new Dictionary<string, string?> { ["Sync__CurrentEpoch"] = "2" });
        var customer = await app.CreateUserAsync($"sync-epoch-{Guid.NewGuid():N}@barbersearch.test");
        await app.AuthenticateAsync(customer.Email.Value);

        var oldEpoch = SyncCursorCodec.Encode(
            1,
            customer.Id,
            SyncResources.Bookings,
            DateTimeOffset.UtcNow.AddMinutes(-1),
            Guid.CreateVersion7());
        using (var old = await app.Client.GetAsync(
                   $"{SYNC}/bookings?cursor={Uri.EscapeDataString(oldEpoch)}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, old.StatusCode);
            Assert.Contains("sync.cursor.reset", await old.Content.ReadAsStringAsync());
        }

        var currentEpoch = SyncCursorCodec.Encode(
            2,
            customer.Id,
            SyncResources.Bookings,
            DateTimeOffset.UtcNow.AddMinutes(-1),
            Guid.CreateVersion7());
        using (var current = await app.Client.GetAsync(
                   $"{SYNC}/bookings?cursor={Uri.EscapeDataString(currentEpoch)}"))
        {
            Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Sync_isolates_users()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Sync Isolation Barber");
        var first = await app.CreateUserAsync($"sync-isolation-a-{Guid.NewGuid():N}@barbersearch.test");
        var second = await app.CreateUserAsync($"sync-isolation-b-{Guid.NewGuid():N}@barbersearch.test");

        var firstBooking = await data.CreateBookingAsync(
            barber,
            first.Id,
            DateTimeOffset.UtcNow.AddDays(4),
            BookingStatus.Pending);
        var secondBooking = await data.CreateBookingAsync(
            barber,
            second.Id,
            DateTimeOffset.UtcNow.AddDays(5),
            BookingStatus.Pending);

        await app.AuthenticateAsync(first.Email.Value);
        using (var own = await app.Client.GetAsync($"{SYNC}/bookings"))
        {
            var body = await ReadAsync<SyncPageResponse<BookingResponse>>(own);
            Assert.Contains(body.Items, item => item.Id == firstBooking.Id);
            Assert.DoesNotContain(body.Items, item => item.Id == secondBooking.Id);
        }

        var firstCursor = SyncCursorCodec.Encode(
            1,
            first.Id,
            SyncResources.Bookings,
            DateTimeOffset.UtcNow,
            Guid.CreateVersion7());
        var secondCursor = SyncCursorCodec.Encode(
            1,
            second.Id,
            SyncResources.Bookings,
            DateTimeOffset.UtcNow,
            Guid.CreateVersion7());

        await app.AuthenticateAsync(second.Email.Value);
        using (var foreignCursor = await app.Client.GetAsync(
                   $"{SYNC}/bookings?cursor={Uri.EscapeDataString(firstCursor)}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, foreignCursor.StatusCode);
            Assert.Contains("sync.cursor.reset", await foreignCursor.Content.ReadAsStringAsync());
        }

        using (var own = await app.Client.GetAsync(
                   $"{SYNC}/bookings?cursor={Uri.EscapeDataString(secondCursor)}"))
        {
            Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        }
    }

    private static async Task<DateTimeOffset> ReadCurrentReviewVersionAsync(TestApp app, Guid reviewId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.Reviews
            .AsNoTracking()
            .Where(review => review.Id == reviewId)
            .Select(review => review.UpdatedAt)
            .SingleAsync();
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<T>(JsonOptions);
        Assert.NotNull(body);

        return body!;
    }
}
