using System.Net;
using System.Text;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки HTTP-клиентов привязки Telegram: клиентского контракта и мастерской обёртки.
/// </summary>
/// <remarks>
/// У клиента — собственные точки <c>api/v1/users/me/telegram[/link|/unlink]</c>; у мастера
/// новых адресов нет: <see cref="ITelegramLinkApi"/> поверх существующих настроек и их
/// <c>telegram</c>-путей. Идентификатор чата сервер наружу не отдаёт — состояние его не
/// содержит, а лишние поля ответа игнорируются.
/// </remarks>
public sealed class TelegramLinkApiTests
{
    private static readonly Uri BaseAddress = new("http://localhost:5243/");

    [Fact]
    public async Task ClientTelegramApi_GetState_ReadsContract()
    {
        var handler = new StubHandler(HttpStatusCode.OK, StateJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
        var api = new ClientTelegramApi(httpClient);

        var state = await api.GetStateAsync();

        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal("/api/v1/users/me/telegram", handler.LastRequestUri!.AbsolutePath);
        Assert.True(state.TelegramLinked);
        Assert.Equal(
            new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero),
            state.TelegramLinkedAt);
        Assert.True(state.BotConfigured);
        Assert.False(state.NotificationsEnabled);
    }

    [Fact]
    public async Task ClientTelegramApi_GetState_DefaultUnlinked_IsParsed()
    {
        const string json = """
            {
              "telegramLinked": false,
              "telegramLinkedAt": null,
              "botConfigured": true,
              "notificationsEnabled": true
            }
            """;

        var handler = new StubHandler(HttpStatusCode.OK, json);
        using var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
        var api = new ClientTelegramApi(httpClient);

        var state = await api.GetStateAsync();

        Assert.False(state.TelegramLinked);
        Assert.Null(state.TelegramLinkedAt);
        Assert.True(state.BotConfigured);
        Assert.True(state.NotificationsEnabled);
    }

    [Fact]
    public async Task ClientTelegramApi_GetState_NullBody_Throws()
    {
        var handler = new StubHandler(HttpStatusCode.OK, "null");
        using var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
        var api = new ClientTelegramApi(httpClient);

        await Assert.ThrowsAsync<InvalidOperationException>(() => api.GetStateAsync());
    }

    [Fact]
    public async Task ClientTelegramApi_CreateLink_PostsAndParsesLink()
    {
        var handler = new StubHandler(HttpStatusCode.OK, LinkJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
        var api = new ClientTelegramApi(httpClient);

        var link = await api.CreateLinkAsync();

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/users/me/telegram/link", handler.LastRequestUri!.AbsolutePath);
        Assert.Equal("CABC123", link.Code);
        Assert.Equal("https://t.me/klipp_bot?start=CABC123", link.DeepLink);
        Assert.Equal(
            new DateTimeOffset(2026, 11, 20, 12, 10, 0, TimeSpan.Zero),
            link.ExpiresAt);
    }

    [Theory]
    [InlineData("notification.telegram.alreadyLinked")]
    [InlineData("notification.telegram.notConfigured")]
    public async Task ClientTelegramApi_CreateLink_Conflict_PropagatesErrorCode(string errorCode)
    {
        var problemJson = $$"""
            {
              "title": "Conflict",
              "status": 409,
              "detail": "Telegram cannot be linked.",
              "errorCodes": ["{{errorCode}}"]
            }
            """;

        var handler = new StubHandler(
            HttpStatusCode.Conflict,
            problemJson,
            "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
        var api = new ClientTelegramApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.CreateLinkAsync());

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains(errorCode, exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ClientTelegramApi_CreateLink_TooManyRequests_Propagates()
    {
        var handler = new StubHandler(
            HttpStatusCode.TooManyRequests,
            """{ "status": 429, "errorCodes": ["rateLimit.exceeded"] }""",
            "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
        var api = new ClientTelegramApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.CreateLinkAsync());

        Assert.Equal(HttpStatusCode.TooManyRequests, exception.StatusCode);
    }

    [Fact]
    public async Task ClientTelegramApi_Unlink_PostsUnlinkPath()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent, string.Empty);
        using var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
        var api = new ClientTelegramApi(httpClient);

        await api.UnlinkAsync();

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/users/me/telegram/unlink", handler.LastRequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task BarberNotificationsApi_GetState_MapsSettingsAndAlwaysEnablesNotifications()
    {
        var handler = new StubHandler(HttpStatusCode.OK, BarberSettingsJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
        var api = new BarberNotificationsApi(httpClient);

        var state = await api.GetStateAsync();

        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal("/api/v1/barber/notification-settings", handler.LastRequestUri!.AbsolutePath);
        Assert.True(state.TelegramLinked);
        Assert.Equal(
            new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero),
            state.TelegramLinkedAt);
        Assert.True(state.BotConfigured);

        // У мастера отдельного флага канала нет: привязанный чат и есть согласие.
        Assert.True(state.NotificationsEnabled);
    }

    [Fact]
    public async Task BarberNotificationsApi_LinkAndUnlink_UseExistingEndpoints()
    {
        var handler = new StubHandler(HttpStatusCode.OK, LinkJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
        var api = new BarberNotificationsApi(httpClient);

        var link = await api.CreateLinkAsync();

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/barber/notifications/telegram/link", handler.LastRequestUri!.AbsolutePath);
        Assert.Equal("CABC123", link.Code);

        handler.StatusCode = HttpStatusCode.NoContent;
        handler.Body = string.Empty;

        await api.UnlinkAsync();

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/barber/notifications/telegram/unlink", handler.LastRequestUri!.AbsolutePath);
    }

    private static string StateJson() => """
        {
          "telegramLinked": true,
          "telegramLinkedAt": "2026-11-20T12:00:00+00:00",
          "botConfigured": true,
          "notificationsEnabled": false
        }
        """;

    private static string BarberSettingsJson() => """
        {
          "isEnabled": true,
          "digestEnabled": true,
          "digestTime": "08:00",
          "leadMinutes": 30,
          "telegramLinked": true,
          "telegramLinkedAt": "2026-11-20T12:00:00+00:00",
          "botConfigured": true
        }
        """;

    private static string LinkJson() => """
        {
          "code": "CABC123",
          "deepLink": "https://t.me/klipp_bot?start=CABC123",
          "expiresAt": "2026-11-20T12:10:00+00:00"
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
        public HttpStatusCode StatusCode { get; set; } = statusCode;

        public string? Body { get; set; } = body;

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

            return new HttpResponseMessage(StatusCode)
            {
                Content = Body is null ? null : new StringContent(Body, Encoding.UTF8, contentType),
            };
        }
    }
}
