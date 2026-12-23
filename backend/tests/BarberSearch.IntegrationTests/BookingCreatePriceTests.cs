using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BarberSearch.Contracts.Bookings.CreateBooking;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Sync;
using BarberSearch.Domain.Bookings;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Ожидаемая цена создания брони на реальной PostgreSQL: совпадение, расхождение,
/// отсутствие поля и повтор ключа идемпотентности до проверки цены.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class BookingCreatePriceTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresFixture _database;

    public BookingCreatePriceTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task Create_WithMatchingExpectedPrice_Returns201AndPersistsServicePrice()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Expected Price Match Barber");
        var customer = await app.CreateUserAsync(CustomerEmail());
        await app.AuthenticateAsync(customer.Email.Value);

        using var response = await CreateBookingAsync(
            app.Client,
            barber,
            FutureStart(),
            $"price-match-{Guid.NewGuid():N}",
            expectedPrice: 45m);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<CreatedResourceResponse>(JsonOptions);
        Assert.NotNull(created);

        var stored = await ReadBookingAsync(app, created.Id);
        Assert.Equal(45m, stored.Price);
        Assert.Equal(BookingStatus.Pending, stored.Status);
    }

    [Fact(Timeout = 180_000)]
    public async Task Create_WithMismatchingExpectedPrice_ReturnsPriceChangedWithoutBooking()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Expected Price Mismatch Barber");
        var customer = await app.CreateUserAsync(CustomerEmail());
        await app.AuthenticateAsync(customer.Email.Value);

        using var response = await CreateBookingAsync(
            app.Client,
            barber,
            FutureStart(),
            $"price-mismatch-{Guid.NewGuid():N}",
            expectedPrice: 40m);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var root = await ReadJsonAsync(response);
        Assert.Contains(
            root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
            code => code == "booking.create.priceChanged");
        Assert.False(root.TryGetProperty("current", out _));
        Assert.Equal(0, await CountCustomerBookingsAsync(app, customer.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task Create_AfterServicePriceChanged_ChecksExpectedPriceAndNullKeepsLegacyBehavior()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Expected Price Changed Barber");
        var customer = await app.CreateUserAsync(CustomerEmail());
        await app.AuthenticateAsync(customer.Email.Value);
        await SetServicePriceAsync(app, barber.Service.Id, 50m);
        var start = FutureStart();

        using (var stale = await CreateBookingAsync(
                   app.Client,
                   barber,
                   start,
                   $"price-stale-{Guid.NewGuid():N}",
                   expectedPrice: 45m))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            var root = await ReadJsonAsync(stale);
            Assert.Contains(
                root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
                code => code == "booking.create.priceChanged");
        }

        Assert.Equal(0, await CountCustomerBookingsAsync(app, customer.Id));

        using (var current = await CreateBookingAsync(
                   app.Client,
                   barber,
                   start,
                   $"price-current-{Guid.NewGuid():N}",
                   expectedPrice: 50m))
        {
            Assert.Equal(HttpStatusCode.Created, current.StatusCode);
        }

        // Веб и старые сборки не передают expectedPrice — проверка цены не выполняется.
        using (var legacy = await CreateBookingAsync(
                   app.Client,
                   barber,
                   start.AddHours(1),
                   $"price-legacy-{Guid.NewGuid():N}",
                   expectedPrice: null))
        {
            Assert.Equal(HttpStatusCode.Created, legacy.StatusCode);
        }

        Assert.Equal(2, await CountCustomerBookingsAsync(app, customer.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task Create_StaleExpectedPriceWithOutOfWindowStart_ReturnsPriceChanged()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Expected Price Window Barber");
        var customer = await app.CreateUserAsync(CustomerEmail());
        await app.AuthenticateAsync(customer.Email.Value);
        await SetServicePriceAsync(app, barber.Service.Id, 50m);

        using var response = await CreateBookingAsync(
            app.Client,
            barber,
            FutureStart().AddDays(100),
            $"price-window-{Guid.NewGuid():N}",
            expectedPrice: 45m);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var root = await ReadJsonAsync(response);
        Assert.Contains(
            root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
            code => code == "booking.create.priceChanged");
        Assert.Equal(0, await CountCustomerBookingsAsync(app, customer.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task Create_StaleExpectedPriceWithInactiveService_ReturnsServiceInactive()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Expected Price Inactive Barber");
        var customer = await app.CreateUserAsync(CustomerEmail());
        await app.AuthenticateAsync(customer.Email.Value);
        await SetServiceActiveAsync(app, barber.Service.Id, isActive: false);

        using var response = await CreateBookingAsync(
            app.Client,
            barber,
            FutureStart(),
            $"price-inactive-{Guid.NewGuid():N}",
            expectedPrice: 40m);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var root = await ReadJsonAsync(response);
        Assert.Contains(
            root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
            code => code == "booking.create.serviceInactive");
        Assert.Equal(0, await CountCustomerBookingsAsync(app, customer.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task Create_RepeatedIdempotencyKeyAfterPriceChange_ReturnsExistingBookingBeforePriceCheck()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Expected Price Repeat Barber");
        var customer = await app.CreateUserAsync(CustomerEmail());
        await app.AuthenticateAsync(customer.Email.Value);
        var start = FutureStart();
        var key = $"price-repeat-{Guid.NewGuid():N}";

        Guid firstId;

        using (var first = await CreateBookingAsync(app.Client, barber, start, key, expectedPrice: 45m))
        {
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            var created = await first.Content.ReadFromJsonAsync<CreatedResourceResponse>(JsonOptions);
            Assert.NotNull(created);
            firstId = created.Id;
        }

        await SetServicePriceAsync(app, barber.Service.Id, 50m);

        using (var repeated = await CreateBookingAsync(app.Client, barber, start, key, expectedPrice: 45m))
        {
            Assert.Equal(HttpStatusCode.Created, repeated.StatusCode);
            var created = await repeated.Content.ReadFromJsonAsync<CreatedResourceResponse>(JsonOptions);
            Assert.NotNull(created);
            Assert.Equal(firstId, created.Id);
        }

        Assert.Equal(1, await CountCustomerBookingsAsync(app, customer.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task BookingListAndDelta_ReturnUpdatedAtVersion()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Updated At Projection Barber");
        var customer = await app.CreateUserAsync(CustomerEmail());
        await app.AuthenticateAsync(customer.Email.Value);

        using var created = await CreateBookingAsync(
            app.Client,
            barber,
            FutureStart(),
            $"updated-at-{Guid.NewGuid():N}",
            expectedPrice: null);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var resource = await created.Content.ReadFromJsonAsync<CreatedResourceResponse>(JsonOptions);
        Assert.NotNull(resource);
        var stored = await ReadBookingAsync(app, resource.Id);

        using (var list = await app.Client.GetAsync("api/bookings?scope=all"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var page = await list.Content.ReadFromJsonAsync<PagedResponse<BookingResponse>>(JsonOptions);
            Assert.NotNull(page);
            var row = Assert.Single(page.Items, item => item.Id == resource.Id);
            Assert.Equal(stored.UpdatedAt, row.UpdatedAt);
            Assert.NotEqual(default, row.UpdatedAt);
        }

        using (var delta = await app.Client.GetAsync("api/v1/sync/bookings"))
        {
            Assert.Equal(HttpStatusCode.OK, delta.StatusCode);
            var page = await delta.Content.ReadFromJsonAsync<SyncPageResponse<BookingResponse>>(JsonOptions);
            Assert.NotNull(page);
            var item = Assert.Single(page.Items, candidate => candidate.Id == resource.Id);
            Assert.NotNull(item.UpdatedAt);
            Assert.NotNull(item.Data);
            Assert.Equal(stored.UpdatedAt, item.UpdatedAt);
            Assert.Equal(stored.UpdatedAt, item.Data.UpdatedAt);
        }
    }

    private static string CustomerEmail() => $"price-create-{Guid.NewGuid():N}@barbersearch.test";

    private static DateTimeOffset FutureStart()
    {
        var date = DateTime.UtcNow.Date.AddDays(30).AddHours(10);

        return new DateTimeOffset(date, TimeSpan.Zero);
    }

    private static Task<HttpResponseMessage> CreateBookingAsync(
        HttpClient client,
        SeededBarber barber,
        DateTimeOffset start,
        string idempotencyKey,
        decimal? expectedPrice)
        => client.PostAsJsonAsync(
            "api/bookings",
            new CreateBookingRequest(
                barber.Profile.Id,
                barber.Service.Id,
                barber.Salon.Id,
                start,
                idempotencyKey,
                null,
                expectedPrice));

    private static async Task SetServicePriceAsync(
        TestApp app,
        Guid barberServiceId,
        decimal price)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE barber_services
            SET price = {price}
            WHERE id = {barberServiceId}
            """);
        Assert.Equal(1, updated);
    }

    private static async Task SetServiceActiveAsync(
        TestApp app,
        Guid barberServiceId,
        bool isActive)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE barber_services
            SET is_active = {isActive}
            WHERE id = {barberServiceId}
            """);
        Assert.Equal(1, updated);
    }

    private static async Task<Booking> ReadBookingAsync(TestApp app, Guid bookingId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.Bookings
            .AsNoTracking()
            .SingleAsync(booking => booking.Id == bookingId);
    }

    private static async Task<int> CountCustomerBookingsAsync(TestApp app, Guid userId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.Bookings
            .AsNoTracking()
            .CountAsync(booking => booking.UserId == userId);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);

        return document.RootElement.Clone();
    }
}
