using System.Net;
using System.Text;
using System.Text.Json;
using BarberSearch.Contracts.Bookings.CreateBooking;
using BarberSearch.Contracts.Bookings.RescheduleBooking;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Bookings;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Поля брони этапа 4 на проводе: ожидаемая цена, ключ и версия переноса, снимок current.
/// </summary>
public sealed class BookingApiTests
{
    private static readonly Guid BarberProfileId = Guid.Parse("9f000000-0000-4000-8000-000000000001");
    private static readonly Guid BarberServiceId = Guid.Parse("9f000000-0000-4000-8000-000000000002");
    private static readonly Guid SalonId = Guid.Parse("9f000000-0000-4000-8000-000000000003");
    private static readonly Guid BookingId = Guid.Parse("9f000000-0000-4000-8000-000000000004");
    private static readonly Guid CreatedId = Guid.Parse("9f000000-0000-4000-8000-000000000005");
    private static readonly DateTimeOffset StartAt = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ExpectedUpdatedAt = new(2026, 12, 19, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CreateBookingAsync_ExpectedPrice_SentInBody()
    {
        var handler = new StubHandler(HttpStatusCode.Created, $$"""{"id":"{{CreatedId:D}}"}""");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BookingsApi(httpClient);

        await api.CreateBookingAsync(new CreateBookingRequest(
            BarberProfileId,
            BarberServiceId,
            SalonId,
            StartAt,
            "key-1",
            null,
            ExpectedPrice: 2400m));

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        Assert.Equal(2400m, root.GetProperty("expectedPrice").GetDecimal());
        Assert.Equal("key-1", root.GetProperty("idempotencyKey").GetString());

        var parsed = JsonSerializer.Deserialize<CreateBookingRequest>(
            handler.LastBody!,
            ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Equal(2400m, parsed.ExpectedPrice);
    }

    [Fact]
    public async Task RescheduleBookingAsync_WithKeyAndVersion_SendsBodyAndClientSurface()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent, string.Empty);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BookingsApi(httpClient);

        await api.RescheduleBookingAsync(
            BookingId,
            StartAt,
            default,
            "reschedule-key",
            ExpectedUpdatedAt);

        Assert.Equal("app", handler.LastHeaders["X-Client-Surface"]);

        var parsed = JsonSerializer.Deserialize<RescheduleBookingRequest>(
            handler.LastBody!,
            ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Equal(StartAt, parsed.StartAt);
        Assert.Equal("reschedule-key", parsed.IdempotencyKey);
        Assert.Equal(ExpectedUpdatedAt, parsed.ExpectedUpdatedAt);
    }

    [Fact]
    public async Task RescheduleBookingAsync_OldCall_SendsNullNewFields()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent, string.Empty);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BookingsApi(httpClient);

        await api.RescheduleBookingAsync(BookingId, StartAt);

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        Assert.Equal(JsonValueKind.Null, root.GetProperty("idempotencyKey").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("expectedUpdatedAt").ValueKind);
        Assert.Equal(StartAt, root.GetProperty("startAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task RescheduleBookingAsync_ConflictWithCurrent_ParsesBookingSnapshot()
    {
        const string problemJson = """
            {
              "status": 409,
              "title": "Conflict",
              "detail": "The booking has changed.",
              "errorCodes": ["booking.update.concurrencyConflict"],
              "current": {
                "resource": "bookings",
                "id": "9f000000-0000-4000-8000-000000000004",
                "updatedAt": "2026-12-19T09:00:00+00:00",
                "data": {
                  "id": "9f000000-0000-4000-8000-000000000004",
                  "status": "Confirmed",
                  "updatedAt": "2026-12-19T09:00:00+00:00"
                }
              }
            }
            """;
        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BookingsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.RescheduleBookingAsync(BookingId, StartAt, default, "key-1"));

        var current = exception.Current.GetValueOrDefault();

        Assert.Equal("bookings", current.GetProperty("resource").GetString());
        Assert.Equal(BookingId.ToString("D"), current.GetProperty("id").GetString());
        Assert.Equal(
            "Confirmed",
            current.GetProperty("data").GetProperty("status").GetString());
    }

    private sealed class StubHandler(HttpStatusCode statusCode, string body) : HttpMessageHandler
    {
        public Dictionary<string, string> LastHeaders { get; private set; } =
            new(StringComparer.Ordinal);

        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastHeaders = request.Headers.ToDictionary(
                header => header.Key,
                header => string.Join(",", header.Value),
                StringComparer.Ordinal);
            LastBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
    }
}
