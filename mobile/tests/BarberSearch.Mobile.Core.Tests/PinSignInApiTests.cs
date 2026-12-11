using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.QuickSignIn;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// HTTP-клиент входа по коду: тела запросов, заголовок авторизации и разбор ответов.
/// </summary>
/// <remarks>
/// Сеть подменяется <see cref="HttpMessageHandler"/>: тест проходит через настоящий
/// <see cref="HttpClient"/> и настоящие настройки JSON, но не поднимает бэкенд. Тела
/// проверяются по именам полей, чтобы лишнее поле не проехало незамеченным.
/// </remarks>
public sealed class PinSignInApiTests
{
    private const string DeviceId = "0192f5a4-0000-7000-8000-000000000001";
    private const string DeviceKey = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
    private const string Pin = "1234";

    private static readonly PinDevice Device = new(DeviceId, DeviceKey);

    private static readonly string[] RegisterFields =
        ["deviceId", "deviceKey", "pin", "deviceName", "platform"];

    private static readonly string[] UnlockFields = ["deviceId", "deviceKey", "pin"];

    private static readonly string[] RevokeFields = ["deviceId", "deviceKey"];

    private const string TokenJson = """
        {
          "accessToken": "access-1",
          "tokenType": "Bearer",
          "expiresInSeconds": 900,
          "refreshToken": "refresh-1",
          "refreshTokenExpiresInSeconds": 1209600
        }
        """;

    [Fact]
    public async Task RegisterAsync_NewBinding_PostsDocumentedBodyWithBearer()
    {
        var handler = new RecordingHandler(
            HttpStatusCode.Created,
            $$"""{ "deviceId": "{{DeviceId}}", "createdAt": "2026-11-15T10:00:00+00:00" }""");
        using var httpClient = CreateClient(handler, bearer: true);
        var api = new PinSignInApi(httpClient);

        var registered = await api.RegisterAsync(Device, Pin);

        Assert.Equal(Device, registered);
        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/auth/quick-sign-in/devices", handler.LastUri!.AbsolutePath);
        Assert.Equal("Bearer", handler.LastAuthorization!.Scheme);
        Assert.Equal("access-1", handler.LastAuthorization.Parameter);

        using var body = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal(
            RegisterFields,
            body.RootElement.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(DeviceId, body.RootElement.GetProperty("deviceId").GetString());
        Assert.Equal(DeviceKey, body.RootElement.GetProperty("deviceKey").GetString());
        Assert.Equal(Pin, body.RootElement.GetProperty("pin").GetString());
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("deviceName").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("platform").ValueKind);
    }

    [Fact]
    public async Task UnlockAsync_CorrectCode_PostsDocumentedBodyWithoutAuthorization()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, TokenJson);
        using var httpClient = CreateClient(handler);
        var api = new PinSignInApi(httpClient);

        await api.UnlockAsync(Device, Pin);

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/auth/quick-sign-in/unlock", handler.LastUri!.AbsolutePath);
        Assert.Null(handler.LastAuthorization);

        using var body = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal(
            UnlockFields,
            body.RootElement.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(DeviceId, body.RootElement.GetProperty("deviceId").GetString());
        Assert.Equal(DeviceKey, body.RootElement.GetProperty("deviceKey").GetString());
        Assert.Equal(Pin, body.RootElement.GetProperty("pin").GetString());
    }

    [Fact]
    public async Task UnlockAsync_Success_ParsesTokenPair()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, TokenJson);
        using var httpClient = CreateClient(handler);
        var api = new PinSignInApi(httpClient);

        var result = await api.UnlockAsync(Device, Pin);

        var success = Assert.IsType<PinUnlockResult.Success>(result);
        Assert.Equal(new StoredTokens("access-1", "refresh-1"), success.Tokens);
    }

    [Fact]
    public async Task UnlockAsync_InvalidWithAttemptsLeft_ReturnsServerCount()
    {
        const string problemJson = """
            {
              "status": 400,
              "detail": "Incorrect code.",
              "errorCodes": ["quickSignIn.invalid"],
              "attemptsLeft": 2
            }
            """;

        var handler = new RecordingHandler(
            HttpStatusCode.BadRequest,
            problemJson,
            "application/problem+json");
        using var httpClient = CreateClient(handler);
        var api = new PinSignInApi(httpClient);

        var result = await api.UnlockAsync(Device, Pin);

        var invalid = Assert.IsType<PinUnlockResult.Invalid>(result);
        Assert.Equal(2, invalid.AttemptsLeft);
    }

    [Fact]
    public async Task UnlockAsync_InvalidWithoutAttemptsLeft_ReturnsNullCount()
    {
        const string problemJson = """
            {
              "status": 400,
              "detail": "Incorrect code.",
              "errorCodes": ["quickSignIn.invalid"]
            }
            """;

        var handler = new RecordingHandler(
            HttpStatusCode.BadRequest,
            problemJson,
            "application/problem+json");
        using var httpClient = CreateClient(handler);
        var api = new PinSignInApi(httpClient);

        var result = await api.UnlockAsync(Device, Pin);

        var invalid = Assert.IsType<PinUnlockResult.Invalid>(result);
        Assert.Null(invalid.AttemptsLeft);
    }

    [Fact]
    public async Task UnlockAsync_Revoked_ReturnsRevoked()
    {
        const string problemJson = """
            {
              "status": 410,
              "detail": "The binding was revoked.",
              "errorCodes": ["quickSignIn.revoked"]
            }
            """;

        var handler = new RecordingHandler(HttpStatusCode.Gone, problemJson, "application/problem+json");
        using var httpClient = CreateClient(handler);
        var api = new PinSignInApi(httpClient);

        var result = await api.UnlockAsync(Device, Pin);

        Assert.IsType<PinUnlockResult.Revoked>(result);
    }

    [Fact]
    public async Task UnlockAsync_TooManyRequests_ReturnsTooManyRequests()
    {
        var handler = new RecordingHandler(HttpStatusCode.TooManyRequests, "{}");
        using var httpClient = CreateClient(handler);
        var api = new PinSignInApi(httpClient);

        var result = await api.UnlockAsync(Device, Pin);

        Assert.IsType<PinUnlockResult.TooManyRequests>(result);
    }

    [Fact]
    public async Task UnlockAsync_InvalidPinFormat_TreatsAnswerAsUnavailable()
    {
        const string problemJson = """
            {
              "status": 400,
              "detail": "The code must be four digits.",
              "errorCodes": ["quickSignIn.pin.format"]
            }
            """;

        var handler = new RecordingHandler(
            HttpStatusCode.BadRequest,
            problemJson,
            "application/problem+json");
        using var httpClient = CreateClient(handler);
        var api = new PinSignInApi(httpClient);

        // Формат — ошибка в запросе, а не неверный код: привязку из-за неё удалять нельзя.
        var result = await api.UnlockAsync(Device, Pin);

        Assert.IsType<PinUnlockResult.Unavailable>(result);
    }

    [Fact]
    public async Task UnlockAsync_ServerError_ReturnsUnavailable()
    {
        var handler = new RecordingHandler(HttpStatusCode.InternalServerError, string.Empty);
        using var httpClient = CreateClient(handler);
        var api = new PinSignInApi(httpClient);

        var result = await api.UnlockAsync(Device, Pin);

        Assert.IsType<PinUnlockResult.Unavailable>(result);
    }

    [Fact]
    public async Task UnlockAsync_NetworkFailure_ReturnsUnavailable()
    {
        var handler = new RecordingHandler(
            HttpStatusCode.OK,
            string.Empty,
            failure: new HttpRequestException("offline"));
        using var httpClient = CreateClient(handler);
        var api = new PinSignInApi(httpClient);

        var result = await api.UnlockAsync(Device, Pin);

        Assert.IsType<PinUnlockResult.Unavailable>(result);
    }

    [Fact]
    public async Task RevokeAsync_Binding_PostsDeviceWithoutAuthorization()
    {
        var handler = new RecordingHandler(HttpStatusCode.NoContent, string.Empty);
        using var httpClient = CreateClient(handler);
        var api = new PinSignInApi(httpClient);

        await api.RevokeAsync(Device);

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/auth/quick-sign-in/devices/revoke", handler.LastUri!.AbsolutePath);
        Assert.Null(handler.LastAuthorization);

        using var body = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal(
            RevokeFields,
            body.RootElement.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(DeviceId, body.RootElement.GetProperty("deviceId").GetString());
        Assert.Equal(DeviceKey, body.RootElement.GetProperty("deviceKey").GetString());
    }

    private static HttpClient CreateClient(HttpMessageHandler handler, bool bearer = false)
    {
        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:5243/"),
        };

        if (bearer)
        {
            client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", "access-1");
        }

        return client;
    }

    /// <summary>
    /// Подменённый обработчик: отдаёт заданный ответ (или бросает заданный сбой) и запоминает
    /// запрос с телом и заголовком авторизации.
    /// </summary>
    private sealed class RecordingHandler(
        HttpStatusCode statusCode,
        string body,
        string contentType = "application/json",
        Exception? failure = null)
        : HttpMessageHandler
    {
        public HttpMethod? LastMethod { get; private set; }

        public Uri? LastUri { get; private set; }

        public string? LastBody { get; private set; }

        public AuthenticationHeaderValue? LastAuthorization { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastMethod = request.Method;
            LastUri = request.RequestUri;
            LastAuthorization = request.Headers.Authorization;
            LastBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);

            if (failure is not null)
            {
                throw failure;
            }

            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, contentType),
            };
        }
    }
}
