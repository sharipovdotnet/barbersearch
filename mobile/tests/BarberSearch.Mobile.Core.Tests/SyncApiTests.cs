using System.Net;
using System.Text;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.Auth.Register;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Auth;
using BarberSearch.Mobile.Core.Api.Sync;
using BarberSearch.Mobile.Core.Auth;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки HTTP-клиента delta-эндпоинтов: маршруты, курсор, лимит, разбор страницы и ошибки.
/// </summary>
/// <remarks>
/// Сеть подменяется <see cref="HttpMessageHandler"/>: тест проходит через настоящий
/// <see cref="HttpClient"/> и общие настройки JSON, но не поднимает бэкенд. Курсор проверяется
/// и как экранированная строка запроса, и после декодирования.
/// </remarks>
public sealed class SyncApiTests
{
    private static readonly Guid BookingId = Guid.Parse("b5000000-0000-4000-8000-000000000001");
    private static readonly Guid UserId = Guid.Parse("b5000000-0000-4000-8000-000000000002");
    private static readonly Guid BarberId = Guid.Parse("b5000000-0000-4000-8000-000000000003");
    private static readonly Guid ServiceId = Guid.Parse("b5000000-0000-4000-8000-000000000004");
    private static readonly Guid SalonId = Guid.Parse("b5000000-0000-4000-8000-000000000005");
    private static readonly DateTimeOffset At = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetBookingsAsync_NoCursor_RequestsSyncBookingsWithLimitOneHundred()
    {
        var handler = new StubHandler(HttpStatusCode.OK, EmptyPage());
        using var httpClient = CreateClient(handler);
        var api = new SyncApi(httpClient);

        await api.GetBookingsAsync(null, 100);

        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal("/api/v1/sync/bookings", handler.LastRequestUri!.AbsolutePath);
        Assert.Equal("?limit=100", handler.LastRequestUri.Query);
    }

    [Fact]
    public async Task GetFavoritesAsync_NoCursor_RequestsSyncFavoritesWithLimitOneHundred()
    {
        var handler = new StubHandler(HttpStatusCode.OK, EmptyPage());
        using var httpClient = CreateClient(handler);
        var api = new SyncApi(httpClient);

        await api.GetFavoritesAsync(null, 100);

        Assert.Equal("/api/v1/sync/favorites", handler.LastRequestUri!.AbsolutePath);
        Assert.Equal("?limit=100", handler.LastRequestUri.Query);
    }

    [Fact]
    public async Task GetReviewsAsync_NoCursor_RequestsSyncReviewsWithLimitOneHundred()
    {
        var handler = new StubHandler(HttpStatusCode.OK, EmptyPage());
        using var httpClient = CreateClient(handler);
        var api = new SyncApi(httpClient);

        await api.GetReviewsAsync(null, 100);

        Assert.Equal("/api/v1/sync/reviews", handler.LastRequestUri!.AbsolutePath);
        Assert.Equal("?limit=100", handler.LastRequestUri.Query);
    }

    [Fact]
    public async Task GetProfileAsync_NoCursor_RequestsSyncProfileWithLimitOneHundred()
    {
        var handler = new StubHandler(HttpStatusCode.OK, EmptyPage());
        using var httpClient = CreateClient(handler);
        var api = new SyncApi(httpClient);

        await api.GetProfileAsync(null, 100);

        Assert.Equal("/api/v1/sync/profile", handler.LastRequestUri!.AbsolutePath);
        Assert.Equal("?limit=100", handler.LastRequestUri.Query);
    }

    [Fact]
    public async Task GetSupportAsync_NoCursor_RequestsSyncSupportWithLimitOneHundred()
    {
        var handler = new StubHandler(HttpStatusCode.OK, EmptyPage());
        using var httpClient = CreateClient(handler);
        var api = new SyncApi(httpClient);

        await api.GetSupportAsync(null, 100);

        Assert.Equal("/api/v1/sync/support", handler.LastRequestUri!.AbsolutePath);
        Assert.Equal("?limit=100", handler.LastRequestUri.Query);
    }

    [Fact]
    public async Task GetProfileAsync_SpecialCursor_EscapesCursorExactlyOnce()
    {
        const string cursor = "a+b/c=d&e";
        var handler = new StubHandler(HttpStatusCode.OK, EmptyPage());
        using var httpClient = CreateClient(handler);
        var api = new SyncApi(httpClient);

        await api.GetProfileAsync(cursor, 100);

        // Плюс, слэш, равно и амперсанд не должны разобраться как часть адреса; повторного
        // экранирования (%252B) быть не должно, иначе сервер получит чужой курсор.
        Assert.Equal(
            "?limit=100&cursor=a%2Bb%2Fc%3Dd%26e",
            handler.LastRequestUri!.Query);
        Assert.DoesNotContain("%25", handler.LastRequestUri.Query, StringComparison.Ordinal);

        var query = handler.LastRequestUri.Query;
        var cursorValue = query[(query.IndexOf("cursor=", StringComparison.Ordinal) + "cursor=".Length)..];

        Assert.Equal(cursor, Uri.UnescapeDataString(cursorValue));
    }

    [Fact]
    public async Task GetBookingsAsync_NullEmptyOrWhitespaceCursor_OmitsCursorParameter()
    {
        var handler = new StubHandler(HttpStatusCode.OK, EmptyPage());
        using var httpClient = CreateClient(handler);
        var api = new SyncApi(httpClient);

        await api.GetBookingsAsync(null, 100);
        Assert.DoesNotContain("cursor", handler.LastRequestUri!.Query, StringComparison.Ordinal);

        await api.GetBookingsAsync(string.Empty, 100);
        Assert.Equal("?limit=100", handler.LastRequestUri.Query);

        await api.GetBookingsAsync("   ", 100);
        Assert.Equal("?limit=100", handler.LastRequestUri.Query);
    }

    [Fact]
    public async Task GetBookingsAsync_PageWithLiveChange_ParsesResponseAndContractDto()
    {
        var handler = new StubHandler(HttpStatusCode.OK, BookingsPageJson());
        using var httpClient = CreateClient(handler);
        var api = new SyncApi(httpClient);

        var page = await api.GetBookingsAsync("cursor-1", 100);

        Assert.Equal("cursor-2", page.NextCursor);
        Assert.True(page.HasMore);

        var item = Assert.Single(page.Items);

        Assert.Equal(BookingId, item.Id);
        Assert.Equal(At, item.UpdatedAt);
        Assert.Null(item.DeletedAt);
        Assert.NotNull(item.Data);
        Assert.Equal(BookingId, item.Data.Id);
        Assert.Equal(BookingStatus.Confirmed, item.Data.Status);
        Assert.Equal(100.50m, item.Data.Price);
    }

    [Fact]
    public async Task GetProfileAsync_ConflictWithoutCurrent_ThrowsWithStatusCodeAndCode()
    {
        const string problem = """
            {
              "status": 409,
              "title": "Conflict",
              "detail": "The cursor belongs to another epoch.",
              "errorCodes": ["sync.cursor.reset"]
            }
            """;
        var handler = new StubHandler(HttpStatusCode.Conflict, problem);
        using var httpClient = CreateClient(handler);
        var api = new SyncApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.GetProfileAsync("cursor-1", 100));

        // Отсутствие расширения current не должно ломать разбор: клиент delta живёт по
        // errorCodes, как и остальные API этапа 2.
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("sync.cursor.reset", exception.ErrorCodes);
    }

    [Fact]
    public async Task GetProfileAsync_Anonymous_DoesNotSendAuthorizationHeader()
    {
        var store = new FakeTokenStore();
        using var session = new TokenSession(store);
        var terminal = new StubHandler(HttpStatusCode.OK, EmptyPage());
        var coordinator = new TokenRefreshCoordinator(new NoopAuthApi(), session);
        var handler = new AuthenticatedHttpHandler(coordinator, session)
        {
            InnerHandler = terminal,
        };
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:5243/"),
        };
        var api = new SyncApi(httpClient);

        await api.GetProfileAsync(null, 100);

        Assert.Null(terminal.LastAuthorizationScheme);
        Assert.Null(terminal.LastAuthorizationParameter);
        Assert.Equal("/api/v1/sync/profile", terminal.LastRequestUri!.AbsolutePath);
    }

    private static HttpClient CreateClient(HttpMessageHandler handler) =>
        new(handler) { BaseAddress = new Uri("http://localhost:5243/") };

    private static string EmptyPage() => """
        {"items":[],"nextCursor":null,"hasMore":false}
        """;

    private static string BookingsPageJson() => $$"""
        {
          "items": [
            {
              "id": "{{BookingId:D}}",
              "updatedAt": "{{At:O}}",
              "deletedAt": null,
              "data": {
                "id": "{{BookingId:D}}",
                "userId": "{{UserId:D}}",
                "barberProfileId": "{{BarberId:D}}",
                "barberServiceId": "{{ServiceId:D}}",
                "salonId": "{{SalonId:D}}",
                "startAt": "{{At:O}}",
                "endAt": "{{At.AddHours(1):O}}",
                "price": 100.50,
                "status": "Confirmed",
                "idempotencyKey": "booking-key",
                "customerNote": null,
                "barberNote": null,
                "cancellationReason": null,
                "createdAt": "{{At:O}}",
                "hasReview": false,
                "barberPhoneNumber": null
              }
            }
          ],
          "nextCursor": "cursor-2",
          "hasMore": true
        }
        """;

    /// <summary>
    /// Последний обработчик цепочки: отвечает сценарием и запоминает запрос.
    /// </summary>
    private sealed class StubHandler(HttpStatusCode statusCode, string body) : HttpMessageHandler
    {
        public HttpMethod? LastMethod { get; private set; }

        public Uri? LastRequestUri { get; private set; }

        public string? LastAuthorizationScheme { get; private set; }

        public string? LastAuthorizationParameter { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastMethod = request.Method;
            LastRequestUri = request.RequestUri;
            LastAuthorizationScheme = request.Headers.Authorization?.Scheme;
            LastAuthorizationParameter = request.Headers.Authorization?.Parameter;

            var response = new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };

            return Task.FromResult(response);
        }
    }

    /// <summary>
    /// Клиент авторизации, который не должен вызываться в анонимном сценарии.
    /// </summary>
    private sealed class NoopAuthApi : IAuthApi
    {
        public Task<Guid> RegisterAsync(
            RegisterRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The sync client must not register.");

        public Task RequestPasswordResetAsync(
            string email,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The sync client must not reset a password.");

        public Task<TokenResponse> LoginAsync(
            string email,
            string password,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The sync client must not log in.");

        public Task<TokenResponse> RefreshAsync(
            string refreshToken,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The sync client must not refresh.");

        public Task LogoutAsync(
            string? refreshToken,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The sync client must not log out.");
    }
}
