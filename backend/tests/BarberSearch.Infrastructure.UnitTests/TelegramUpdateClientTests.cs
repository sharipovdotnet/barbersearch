using System.Net;
using System.Text;
using BarberSearch.Contracts.Common;
using BarberSearch.Infrastructure.Telegram;
using BarberSearch.Infrastructure.UnitTests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Контракт исходящего polling Bot API: параметры <c>getUpdates</c>/<c>deleteWebhook</c>,
/// разбор безопасной части ответа и отличие <c>409</c> от временных ошибок.
/// </summary>
/// <remarks>
/// Настоящий Bot API не вызывается: <see cref="IHttpClientFactory"/> подменён, запросы
/// перехватываются <see cref="HttpMessageHandler"/> в памяти.
/// </remarks>
public class TelegramUpdateClientTests
{
    [Fact]
    public async Task GetUpdates_posts_short_poll_parameters_and_maps_message_updates()
    {
        var handler = new RecordingHandler(_ => JsonResponse(
            """
            {
              "ok": true,
              "result": [
                {"update_id": 10, "message": {"text": "/start ABC", "chat": {"id": 777}}},
                {"update_id": 11, "edited_message": {"text": "ignored"}},
                {"update_id": 12}
              ]
            }
            """));
        var factory = new StubHttpClientFactory(handler);
        var client = CreateClient(factory, ConfiguredOptions());

        var result = await client.GetUpdatesAsync(offset: 5, limit: 100);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, result.Value.Count);
        Assert.Equal(10, result.Value[0].UpdateId);
        Assert.Equal("/start ABC", result.Value[0].Message?.Text);
        Assert.Equal(777, result.Value[0].Message?.Chat?.Id);
        Assert.Null(result.Value[1].Message);
        Assert.Null(result.Value[2].Message);

        // Тот же именованный клиент, что у отправки: IP-пин и таймаут действуют и здесь.
        Assert.Equal(TelegramSender.HTTP_CLIENT_NAME, factory.LastName);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(
            "https://api.telegram.org/bot123456:test/getUpdates",
            request.Url);

        var body = WebUtility.UrlDecode(request.Body);
        Assert.Contains("offset=5", body, StringComparison.Ordinal);
        Assert.Contains("limit=100", body, StringComparison.Ordinal);
        Assert.Contains("timeout=0", body, StringComparison.Ordinal);
        Assert.Contains("allowed_updates=[\"message\"]", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetUpdates_http_409_maps_to_webhook_conflict()
    {
        var handler = new RecordingHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.Conflict));
        var client = CreateClient(
            new StubHttpClientFactory(handler),
            ConfiguredOptions());

        var result = await client.GetUpdatesAsync(0, 100);

        Assert.True(result.IsFailure);
        Assert.Equal(
            ApiErrorCodes.Notification.TelegramWebhookConflict,
            result.Error.Errors[0].Code);
    }

    [Fact]
    public async Task GetUpdates_maps_sender_username_and_missing_from_stays_null()
    {
        var handler = new RecordingHandler(_ => JsonResponse(
            """
            {
              "ok": true,
              "result": [
                {
                  "update_id": 20,
                  "message": {
                    "text": "/start VAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
                    "chat": {"id": 888},
                    "from": {"username": "Ivan_Barber", "first_name": "Ivan"}
                  }
                },
                {
                  "update_id": 21,
                  "message": {"text": "/start ABC", "chat": {"id": 889}}
                }
              ]
            }
            """));
        var client = CreateClient(
            new StubHttpClientFactory(handler),
            ConfiguredOptions());

        var result = await client.GetUpdatesAsync(0, 100);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Count);
        Assert.Equal("Ivan_Barber", result.Value[0].Message?.From?.Username);
        Assert.Equal(888, result.Value[0].Message?.Chat?.Id);
        Assert.Null(result.Value[1].Message?.From);
    }

    [Fact]
    public async Task GetUpdates_ok_false_with_error_409_maps_to_webhook_conflict()
    {
        var handler = new RecordingHandler(_ => JsonResponse(
            """{"ok":false,"error_code":409,"description":"Conflict"}"""));
        var client = CreateClient(
            new StubHttpClientFactory(handler),
            ConfiguredOptions());

        var result = await client.GetUpdatesAsync(0, 100);

        Assert.True(result.IsFailure);
        Assert.Equal(
            ApiErrorCodes.Notification.TelegramWebhookConflict,
            result.Error.Errors[0].Code);
    }

    [Fact]
    public async Task GetUpdates_http_error_maps_to_polling_failure()
    {
        var handler = new RecordingHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var client = CreateClient(
            new StubHttpClientFactory(handler),
            ConfiguredOptions());

        var result = await client.GetUpdatesAsync(0, 100);

        Assert.True(result.IsFailure);
        Assert.Equal(
            ApiErrorCodes.Notification.TelegramPollingFailed,
            result.Error.Errors[0].Code);
    }

    [Fact]
    public async Task GetUpdates_malformed_json_maps_to_polling_failure()
    {
        var handler = new RecordingHandler(_ => JsonResponse("not json"));
        var client = CreateClient(
            new StubHttpClientFactory(handler),
            ConfiguredOptions());

        var result = await client.GetUpdatesAsync(0, 100);

        Assert.True(result.IsFailure);
        Assert.Equal(
            ApiErrorCodes.Notification.TelegramPollingFailed,
            result.Error.Errors[0].Code);
    }

    [Fact]
    public async Task DeleteWebhook_posts_drop_pending_updates_false()
    {
        var handler = new RecordingHandler(_ => JsonResponse("""{"ok":true,"result":true}"""));
        var factory = new StubHttpClientFactory(handler);
        var client = CreateClient(factory, ConfiguredOptions());

        var result = await client.DeleteWebhookAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(TelegramSender.HTTP_CLIENT_NAME, factory.LastName);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(
            "https://api.telegram.org/bot123456:test/deleteWebhook",
            request.Url);
        Assert.Contains(
            "drop_pending_updates=false",
            WebUtility.UrlDecode(request.Body),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeleteWebhook_http_error_maps_to_polling_failure()
    {
        var handler = new RecordingHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.BadGateway));
        var client = CreateClient(
            new StubHttpClientFactory(handler),
            ConfiguredOptions());

        var result = await client.DeleteWebhookAsync();

        Assert.True(result.IsFailure);
        Assert.Equal(
            ApiErrorCodes.Notification.TelegramPollingFailed,
            result.Error.Errors[0].Code);
    }

    [Fact]
    public async Task Unconfigured_bot_never_calls_http_client()
    {
        var handler = new RecordingHandler(_ =>
            throw new InvalidOperationException("HTTP must not be called."));
        var client = CreateClient(
            new StubHttpClientFactory(handler),
            new TelegramOptions { UpdateMode = "polling" });

        var updates = await client.GetUpdatesAsync(0, 100);
        var deleted = await client.DeleteWebhookAsync();

        Assert.True(updates.IsFailure);
        Assert.Equal(
            ApiErrorCodes.Notification.TelegramPollingFailed,
            updates.Error.Errors[0].Code);
        Assert.True(deleted.IsFailure);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Failure_logs_do_not_contain_token_or_response_body()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(
                """{"ok":false,"description":"sensitive response body"}""",
                Encoding.UTF8,
                "application/json")
        });
        var logger = new RecordingLogger<TelegramUpdateClient>();
        var client = new TelegramUpdateClient(
            new StubHttpClientFactory(handler),
            ConfiguredOptions(),
            logger);

        var result = await client.GetUpdatesAsync(0, 100);

        Assert.True(result.IsFailure);
        var logged = string.Join(" ", logger.Messages);
        Assert.DoesNotContain("123456:test", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("sensitive response body", logged, StringComparison.Ordinal);
    }

    private static TelegramOptions ConfiguredOptions() => new()
    {
        BotToken = "123456:test",
        BotUsername = "test_bot",
        UpdateMode = "polling"
    };

    private static TelegramUpdateClient CreateClient(
        IHttpClientFactory factory,
        TelegramOptions options)
        => new(factory, options, NullLogger<TelegramUpdateClient>.Instance);

    private static HttpResponseMessage JsonResponse(string json)
        => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed record RecordedRequest(HttpMethod Method, string Url, string Body);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
            => _respond = respond;

        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);

            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri?.ToString() ?? string.Empty,
                body));

            return _respond(request);
        }
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public StubHttpClientFactory(HttpMessageHandler handler) => _handler = handler;

        public string? LastName { get; private set; }

        public HttpClient CreateClient(string name)
        {
            LastName = name;

            return new HttpClient(_handler, disposeHandler: false);
        }
    }
}
