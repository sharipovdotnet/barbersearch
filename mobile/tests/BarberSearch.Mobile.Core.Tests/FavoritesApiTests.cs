using System.Net;
using System.Text;
using System.Text.Json;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Favorites;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки клиента избранного: адреса, разбор списка и коды ошибок.
/// </summary>
/// <remarks>
/// Сеть подменяется <see cref="HttpMessageHandler"/>: тест проходит через настоящий
/// <see cref="HttpClient"/> и настоящие настройки JSON (<see cref="ApiJson.Options"/>),
/// не поднимая бэкенд. Записи тела не несут — сервер берёт всё из маршрута и токена,
/// поэтому проверяется сам адрес и метод.
/// </remarks>
public sealed class FavoritesApiTests
{
    private static readonly Guid UserId = Guid.Parse("9e100000-0000-4000-8000-0000000000b1");
    private static readonly Guid BarberProfileId = Guid.Parse("9e100000-0000-4000-8000-0000000000b2");

    [Fact]
    public async Task GetFavoritesAsync_Request_SendsGetToMyFavorites()
    {
        var handler = new StubHandler(HttpStatusCode.OK, FavoritesJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new FavoritesApi(httpClient);

        await api.GetFavoritesAsync();

        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal("/api/v1/users/me/favorites", handler.LastRequestUri!.AbsolutePath);

        // Никаких параметров: владельца сервер берёт из токена.
        Assert.Equal(string.Empty, handler.LastRequestUri.Query);
    }

    [Fact]
    public async Task GetFavoritesAsync_Items_ParsesEveryField()
    {
        var handler = new StubHandler(HttpStatusCode.OK, FavoritesJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new FavoritesApi(httpClient);

        var favorites = await api.GetFavoritesAsync();

        var item = Assert.Single(favorites.Items);

        Assert.Equal(BarberProfileId, item.BarberProfileId);
        Assert.Equal("Тимур Мастеров", item.DisplayName);
        Assert.Equal("/api/media/avatars/aaaa.webp", item.AvatarUrl);
        Assert.Equal(Grade.SeniorBarber, item.Grade);
        Assert.Equal(4.87m, item.Rating);
        Assert.Equal(12, item.ReviewsCount);
        Assert.True(item.IsVerified);
        Assert.True(item.IsActive);
        Assert.Equal("E2E Studio", item.PrimarySalonName);
        Assert.Equal("Москва", item.City);
        Assert.Equal(PlaceKind.Salon, item.PrimaryPlaceKind);
        Assert.Equal(new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.Zero), item.AddedAt);
    }

    [Fact]
    public async Task GetFavoritesAsync_EmptyItems_ReturnsEmptyList()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{ "items": [] }""");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new FavoritesApi(httpClient);

        var favorites = await api.GetFavoritesAsync();

        Assert.Empty(favorites.Items);
    }

    [Fact]
    public async Task AddFavoriteAsync_Request_SendsPostWithoutBody()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new FavoritesApi(httpClient);

        await api.AddFavoriteAsync(UserId, BarberProfileId);

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal(
            $"/api/v1/users/{UserId:D}/favorites/{BarberProfileId:D}",
            handler.LastRequestUri!.AbsolutePath);
        Assert.Null(handler.LastBody);
    }

    [Fact]
    public async Task RemoveFavoriteAsync_Request_SendsDeleteWithoutBody()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new FavoritesApi(httpClient);

        await api.RemoveFavoriteAsync(UserId, BarberProfileId);

        Assert.Equal(HttpMethod.Delete, handler.LastMethod);
        Assert.Equal(
            $"/api/v1/users/{UserId:D}/favorites/{BarberProfileId:D}",
            handler.LastRequestUri!.AbsolutePath);
        Assert.Null(handler.LastBody);
    }

    [Fact]
    public async Task AddFavoriteAsync_Duplicate_ThrowsWithConflictCode()
    {
        const string problemJson = """
            {
              "title": "Conflict",
              "status": 409,
              "detail": "The barber profile is already in favorites.",
              "errorCodes": ["user.addFavorite.duplicate"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new FavoritesApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.AddFavoriteAsync(UserId, BarberProfileId));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("user.addFavorite.duplicate", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task RemoveFavoriteAsync_Missing_ThrowsNotFoundCode()
    {
        const string problemJson = """
            {
              "title": "Not Found",
              "status": 404,
              "detail": "The barber profile is not in favorites.",
              "errorCodes": ["user.removeFavorite.notFound"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.NotFound, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new FavoritesApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.RemoveFavoriteAsync(UserId, BarberProfileId));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Contains("user.removeFavorite.notFound", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task AddFavoriteAsync_Unauthorized_ThrowsWithStatusCode()
    {
        var handler = new StubHandler(HttpStatusCode.Unauthorized);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new FavoritesApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.AddFavoriteAsync(UserId, BarberProfileId));

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
    }

    [Fact]
    public async Task GetFavoritesAsync_EmptyBody_ThrowsInsteadOfReturningNothing()
    {
        // Пустое тело — не JSON-значение null: чтение падает на разборе ещё до проверки
        // на null, поэтому InvalidOperationException из клиента здесь недостижима.
        var handler = new StubHandler(HttpStatusCode.OK, string.Empty);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new FavoritesApi(httpClient);

        await Assert.ThrowsAsync<JsonException>(() => api.GetFavoritesAsync());
    }

    [Fact]
    public async Task GetFavoritesAsync_NullJsonBody_ThrowsInvalidOperationException()
    {
        // Литерал null разбирается в null, и только здесь срабатывает защита контракта:
        // пустой список и потерянное тело — разные состояния.
        var handler = new StubHandler(HttpStatusCode.OK, "null");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new FavoritesApi(httpClient);

        await Assert.ThrowsAsync<InvalidOperationException>(() => api.GetFavoritesAsync());
    }

    /// <summary>
    /// Ответ списка: строка со всеми полями, включая строковые перечисления.
    /// </summary>
    private static string FavoritesJson() => $$"""
        {
          "items": [
            {
              "barberProfileId": "{{BarberProfileId:D}}",
              "displayName": "Тимур Мастеров",
              "avatarUrl": "/api/media/avatars/aaaa.webp",
              "grade": "SeniorBarber",
              "rating": 4.87,
              "reviewsCount": 12,
              "isVerified": true,
              "isActive": true,
              "primarySalonName": "E2E Studio",
              "city": "Москва",
              "primaryPlaceKind": "Salon",
              "addedAt": "2026-11-15T10:00:00+00:00"
            }
          ]
        }
        """;

    /// <summary>
    /// Подменённый обработчик: отдаёт заданный ответ и запоминает метод, адрес и тело.
    /// </summary>
    private sealed class StubHandler(
        HttpStatusCode statusCode,
        string? body = null,
        string contentType = "application/json")
        : HttpMessageHandler
    {
        public HttpMethod? LastMethod { get; private set; }

        public Uri? LastRequestUri { get; private set; }

        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastMethod = request.Method;
            LastRequestUri = request.RequestUri;
            LastBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(statusCode)
            {
                Content = body is null ? null : new StringContent(body, Encoding.UTF8, contentType),
            };
        }
    }
}
