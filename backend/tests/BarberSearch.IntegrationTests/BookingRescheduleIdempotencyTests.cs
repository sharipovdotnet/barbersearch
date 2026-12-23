using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Bookings.RescheduleBooking;
using BarberSearch.Domain.Bookings;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Идемпотентность и версия переноса на реальной PostgreSQL: повтор после успеха, отмены и
/// завершения, конфликт ключа, устаревшая версия, <c>current</c> и старое тело без новых полей.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class BookingRescheduleIdempotencyTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresFixture _database;

    public BookingRescheduleIdempotencyTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task Reschedule_RepeatedKeyAndTimeAfterCancellation_Returns204WithoutSecondWrite()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Reschedule Repeat Cancel Barber");
        var customer = await app.CreateUserAsync(CustomerEmail());
        var start = FutureStart();
        var target = start.AddHours(1);
        var key = $"cancel-repeat-{Guid.NewGuid():N}";
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            start,
            BookingStatus.Confirmed);
        await app.AuthenticateAsync(customer.Email.Value);

        using (var first = await RescheduleAsync(app.Client, booking.Id, target, key))
        {
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        }

        using (var cancel = await app.Client.PostAsync(
                   $"api/bookings/{booking.Id}/cancellation",
                   null))
        {
            Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        }

        var afterCancel = await ReadBookingAsync(app, booking.Id);
        var pushCountAfterCancel = await CountPushNotificationsAsync(app, booking.Id);
        Assert.Equal(BookingStatus.Cancelled, afterCancel.Status);
        Assert.Equal(target, afterCancel.StartAt);

        using (var repeated = await RescheduleAsync(app.Client, booking.Id, target, key))
        {
            Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        }

        var afterRepeat = await ReadBookingAsync(app, booking.Id);
        Assert.Equal(BookingStatus.Cancelled, afterRepeat.Status);
        Assert.Equal(target, afterRepeat.StartAt);
        Assert.Equal(afterCancel.UpdatedAt, afterRepeat.UpdatedAt);
        Assert.Equal(pushCountAfterCancel, await CountPushNotificationsAsync(app, booking.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task Reschedule_RepeatedKeyAndTimeAfterCompletion_Returns204WithoutSecondWrite()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Reschedule Repeat Complete Barber");
        var customer = await app.CreateUserAsync(CustomerEmail());
        var start = FutureStart();
        var target = start.AddHours(1);
        var key = $"complete-repeat-{Guid.NewGuid():N}";
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            start,
            BookingStatus.Confirmed);
        await app.AuthenticateAsync(customer.Email.Value);

        using (var first = await RescheduleAsync(app.Client, booking.Id, target, key))
        {
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        }

        await app.AuthenticateAsync(barber.User.Email.Value);
        using (var complete = await app.Client.PostAsync(
                   $"api/bookings/{booking.Id}/completion",
                   null))
        {
            Assert.Equal(HttpStatusCode.NoContent, complete.StatusCode);
        }

        var afterComplete = await ReadBookingAsync(app, booking.Id);
        var pushCountAfterComplete = await CountPushNotificationsAsync(app, booking.Id);
        Assert.Equal(BookingStatus.Completed, afterComplete.Status);

        await app.AuthenticateAsync(customer.Email.Value);
        using (var repeated = await RescheduleAsync(app.Client, booking.Id, target, key))
        {
            Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        }

        var afterRepeat = await ReadBookingAsync(app, booking.Id);
        Assert.Equal(BookingStatus.Completed, afterRepeat.Status);
        Assert.Equal(target, afterRepeat.StartAt);
        Assert.Equal(afterComplete.UpdatedAt, afterRepeat.UpdatedAt);
        Assert.Equal(pushCountAfterComplete, await CountPushNotificationsAsync(app, booking.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task Reschedule_SameKeyDifferentTime_Returns409IdempotencyConflictWithCurrent()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Reschedule Key Conflict Barber");
        var customer = await app.CreateUserAsync(CustomerEmail());
        var start = FutureStart();
        var target = start.AddHours(1);
        var otherTarget = start.AddHours(2);
        var key = $"conflict-key-{Guid.NewGuid():N}";
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            start,
            BookingStatus.Confirmed);
        await app.AuthenticateAsync(customer.Email.Value);

        using (var first = await RescheduleAsync(app.Client, booking.Id, target, key))
        {
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        }

        var stored = await ReadBookingAsync(app, booking.Id);

        using (var conflict = await RescheduleAsync(app.Client, booking.Id, otherTarget, key))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            var root = await ReadJsonAsync(conflict);
            Assert.Contains(
                root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
                code => code == "booking.reschedule.idempotencyConflict");
            var current = root.GetProperty("current");
            Assert.Equal("bookings", current.GetProperty("resource").GetString());
            Assert.Equal(booking.Id, current.GetProperty("id").GetGuid());
            Assert.Equal(stored.UpdatedAt, current.GetProperty("updatedAt").GetDateTimeOffset());
            Assert.Equal(target, current.GetProperty("data").GetProperty("startAt").GetDateTimeOffset());
            Assert.Equal(
                stored.UpdatedAt,
                current.GetProperty("data").GetProperty("updatedAt").GetDateTimeOffset());
        }

        var unchanged = await ReadBookingAsync(app, booking.Id);
        Assert.Equal(target, unchanged.StartAt);
        Assert.Equal(stored.UpdatedAt, unchanged.UpdatedAt);
    }

    [Fact(Timeout = 180_000)]
    public async Task Reschedule_StaleExpectedUpdatedAt_Returns409ConcurrencyConflictWithCurrent()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Reschedule Version Conflict Barber");
        var customer = await app.CreateUserAsync(CustomerEmail());
        var start = FutureStart();
        var intermediate = start.AddHours(1);
        var target = start.AddHours(2);
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            start,
            BookingStatus.Confirmed);
        await app.AuthenticateAsync(customer.Email.Value);
        var staleVersion = (await ReadBookingAsync(app, booking.Id)).UpdatedAt;

        using (var move = await RescheduleAsync(app.Client, booking.Id, intermediate))
        {
            Assert.Equal(HttpStatusCode.NoContent, move.StatusCode);
        }

        var currentVersion = (await ReadBookingAsync(app, booking.Id)).UpdatedAt;
        Assert.NotEqual(staleVersion, currentVersion);

        using (var conflict = await RescheduleAsync(
                   app.Client,
                   booking.Id,
                   target,
                   idempotencyKey: null,
                   expectedUpdatedAt: staleVersion))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            var root = await ReadJsonAsync(conflict);
            Assert.Contains(
                root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
                code => code == "booking.update.concurrencyConflict");
            var current = root.GetProperty("current");
            Assert.Equal("bookings", current.GetProperty("resource").GetString());
            Assert.Equal(currentVersion, current.GetProperty("updatedAt").GetDateTimeOffset());
            Assert.Equal(
                intermediate,
                current.GetProperty("data").GetProperty("startAt").GetDateTimeOffset());
            Assert.Equal(
                currentVersion,
                current.GetProperty("data").GetProperty("updatedAt").GetDateTimeOffset());
        }

        var unchanged = await ReadBookingAsync(app, booking.Id);
        Assert.Equal(intermediate, unchanged.StartAt);
    }

    [Fact(Timeout = 180_000)]
    public async Task Reschedule_LegacyBodyWithoutNewFields_KeepsBehaviorAndClearsKey()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Reschedule Legacy Body Barber");
        var customer = await app.CreateUserAsync(CustomerEmail());
        var start = FutureStart();
        var target = start.AddHours(1);
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            start,
            BookingStatus.Confirmed);
        await app.AuthenticateAsync(customer.Email.Value);
        using (var first = await RescheduleAsync(app.Client, booking.Id, target, "legacy-key"))
        {
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        }

        using var content = new StringContent(
            $$"""{"startAt":"{{target.AddHours(1):O}}"}""",
            Encoding.UTF8,
            "application/json");
        using (var legacy = await app.Client.PostAsync(
                   $"api/bookings/{booking.Id}/reschedule",
                   content))
        {
            Assert.Equal(HttpStatusCode.NoContent, legacy.StatusCode);
        }

        var stored = await ReadBookingAsync(app, booking.Id);
        Assert.Equal(target.AddHours(1), stored.StartAt);
        Assert.Null(stored.RescheduleIdempotencyKey);
    }

    [Fact(Timeout = 180_000)]
    public async Task Reschedule_OverlapAndStatusConflicts_IncludeCurrent()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Reschedule Current Conflict Barber");
        var customer = await app.CreateUserAsync(CustomerEmail());
        var other = await app.CreateUserAsync(CustomerEmail());
        var start = FutureStart();
        var occupied = start.AddHours(1);
        var target = start.AddHours(2);
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            start,
            BookingStatus.Confirmed);
        await data.CreateBookingAsync(barber, other.Id, occupied, BookingStatus.Confirmed);
        await app.AuthenticateAsync(customer.Email.Value);

        using (var overlap = await RescheduleAsync(app.Client, booking.Id, occupied))
        {
            Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
            var root = await ReadJsonAsync(overlap);
            Assert.Contains(
                root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
                code => code == "booking.reschedule.overlap");
            Assert.Equal(
                booking.Id,
                root.GetProperty("current").GetProperty("data").GetProperty("id").GetGuid());
        }

        using (var cancel = await app.Client.PostAsync(
                   $"api/bookings/{booking.Id}/cancellation",
                   null))
        {
            Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        }

        using (var terminal = await RescheduleAsync(app.Client, booking.Id, target))
        {
            Assert.Equal(HttpStatusCode.Conflict, terminal.StatusCode);
            var root = await ReadJsonAsync(terminal);
            Assert.Contains(
                root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
                code => code == "booking.reschedule.status");
            Assert.Equal(
                "Cancelled",
                root.GetProperty("current").GetProperty("data").GetProperty("status").GetString());
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Reschedule_MissingBooking_Returns404WithoutCurrent()
    {
        await using var app = await TestApp.StartAsync(_database);
        var customer = await app.CreateUserAsync(CustomerEmail());
        await app.AuthenticateAsync(customer.Email.Value);

        using var response = await RescheduleAsync(
            app.Client,
            Guid.CreateVersion7(),
            FutureStart());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var root = await ReadJsonAsync(response);
        Assert.False(root.TryGetProperty("current", out _));
    }

    private static string CustomerEmail() => $"reschedule-idem-{Guid.NewGuid():N}@barbersearch.test";

    private static DateTimeOffset FutureStart()
    {
        var date = DateTime.UtcNow.Date.AddDays(1).AddHours(10);

        return new DateTimeOffset(date, TimeSpan.Zero);
    }

    private static Task<HttpResponseMessage> RescheduleAsync(
        HttpClient client,
        Guid bookingId,
        DateTimeOffset startAt,
        string? idempotencyKey = null,
        DateTimeOffset? expectedUpdatedAt = null)
        => client.PostAsJsonAsync(
            $"api/bookings/{bookingId}/reschedule",
            new RescheduleBookingRequest(startAt, idempotencyKey, expectedUpdatedAt));

    private static async Task<Booking> ReadBookingAsync(TestApp app, Guid bookingId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.Bookings
            .AsNoTracking()
            .SingleAsync(booking => booking.Id == bookingId);
    }

    private static async Task<int> CountPushNotificationsAsync(TestApp app, Guid bookingId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.PushNotifications
            .AsNoTracking()
            .CountAsync(notification => notification.BookingId == bookingId);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);

        return document.RootElement.Clone();
    }
}
