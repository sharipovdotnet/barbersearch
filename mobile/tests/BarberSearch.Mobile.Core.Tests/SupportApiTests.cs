using System.Net;
using System.Text;
using System.Text.Json;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Support;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки HTTP-клиента поддержки: адреса, параметры, тела, разбор ответов и ошибок.
/// </summary>
/// <remarks>
/// Сеть подменяется <see cref="HttpMessageHandler"/>: тест проходит через настоящий
/// <see cref="HttpClient"/> и настоящие настройки JSON, но не поднимает бэкенд. Курсор
/// непрозрачен, поэтому проверяется и экранированный адрес, и декодированное значение.
/// </remarks>
public sealed class SupportApiTests
{
    private static readonly Guid RequestId = Guid.Parse("9e300000-0000-4000-8000-0000000000a1");
    private static readonly Guid MessageId = Guid.Parse("9e300000-0000-4000-8000-0000000000a2");
    private const string ClientMessageId = "0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task GetActiveRequestAsync_NoActiveRequest_ReturnsNull()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{"request":null}""");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);

        var active = await api.GetActiveRequestAsync();

        Assert.Null(active);
        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal("/api/v1/support/active", handler.LastRequestUri!.AbsolutePath);
        Assert.Equal(string.Empty, handler.LastRequestUri.Query);
    }

    [Fact]
    public async Task GetActiveRequestAsync_RequestPresent_ParsesDetailAndMessages()
    {
        var handler = new StubHandler(HttpStatusCode.OK, $$"""{"request":{{DetailJson()}}}""");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);

        var active = await api.GetActiveRequestAsync();

        Assert.NotNull(active);
        Assert.Equal(RequestId, active.Id);
        Assert.Equal(SupportTopic.Booking, active.Topic);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, active.Status);
        Assert.True(active.HasUnread);
        Assert.Equal(
            new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero),
            active.CreatedAt);
        Assert.Equal(
            new DateTimeOffset(2026, 12, 10, 10, 5, 0, TimeSpan.Zero),
            active.LastMessageAt);
        Assert.Null(active.ClosedAt);

        var message = Assert.Single(active.Messages);

        Assert.Equal(MessageId, message.Id);
        Assert.Equal(SupportMessageSender.Customer, message.Sender);
        Assert.Equal("Не могу отменить запись", message.Body);
        Assert.Equal(
            new DateTimeOffset(2026, 12, 10, 10, 5, 0, TimeSpan.Zero),
            message.CreatedAt);
    }

    [Fact]
    public async Task GetRequestsAsync_FirstPage_SendsDefaultPageSizeWithoutCursor()
    {
        var handler = new StubHandler(HttpStatusCode.OK, SummaryPageJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);

        var page = await api.GetRequestsAsync();

        var query = QueryParameters(handler.LastRequestUri!);

        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal("/api/v1/support/requests", handler.LastRequestUri!.AbsolutePath);
        Assert.Equal("10", query["pageSize"]);
        Assert.False(query.ContainsKey("cursor"));

        var summary = Assert.Single(page.Items);

        Assert.Equal(RequestId, summary.Id);
        Assert.Equal(SupportTopic.Payment, summary.Topic);
        Assert.Equal(SupportRequestStatus.Closed, summary.Status);
        Assert.Equal(
            new DateTimeOffset(2026, 12, 2, 11, 0, 0, TimeSpan.Zero),
            summary.ClosedAt);
        Assert.Equal("Оплата прошла", summary.LastMessagePreview);
        Assert.Equal(SupportMessageSender.Operator, summary.LastMessageSender);
        Assert.Equal("next-1", page.NextCursor);
    }

    [Fact]
    public async Task GetRequestsAsync_NextPage_EscapesCursorAndSendsPageSize()
    {
        const string cursor = "abc+/=def";

        var handler = new StubHandler(HttpStatusCode.OK, """{"items":[],"nextCursor":null}""");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);

        var page = await api.GetRequestsAsync(cursor, pageSize: 25);

        var rawQuery = handler.LastRequestUri!.Query;
        var query = QueryParameters(handler.LastRequestUri);

        Assert.Contains("pageSize=25", rawQuery, StringComparison.Ordinal);
        Assert.Contains("cursor=abc%2B%2F%3Ddef", rawQuery, StringComparison.Ordinal);
        Assert.Equal(cursor, query["cursor"]);
        Assert.Null(page.NextCursor);
        Assert.Empty(page.Items);
    }

    [Fact]
    public async Task CreateRequestAsync_Request_SendsContractAndParsesDetail()
    {
        var handler = new StubHandler(HttpStatusCode.Created, DetailJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);
        var request = new CreateSupportRequestRequest(
            SupportTopic.Booking,
            "Не могу отменить запись",
            ClientMessageId);

        var created = await api.CreateRequestAsync(request);

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/support/requests", handler.LastRequestUri!.AbsolutePath);

        using (var document = JsonDocument.Parse(handler.LastBody!))
        {
            var root = document.RootElement;

            // Тема уходит именем значения перечисления: ApiJson.Options пишет её строкой.
            Assert.Equal("Booking", root.GetProperty("topic").GetString());
            Assert.Equal("Не могу отменить запись", root.GetProperty("message").GetString());
            Assert.Equal(ClientMessageId, root.GetProperty("clientMessageId").GetString());
            Assert.False(root.TryGetProperty("userId", out _));
        }

        Assert.Equal(RequestId, created.Id);
        Assert.Equal(SupportTopic.Booking, created.Topic);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, created.Status);
        Assert.Equal("Не могу отменить запись", Assert.Single(created.Messages).Body);
    }

    [Fact]
    public async Task CreateRequestAsync_WithIdempotencyKey_SendsBothKeys()
    {
        var handler = new StubHandler(HttpStatusCode.Created, DetailJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);
        var request = new CreateSupportRequestRequest(
            SupportTopic.Booking,
            "Не могу отменить запись",
            ClientMessageId,
            "support-key");

        await api.CreateRequestAsync(request);

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        Assert.Equal("support-key", root.GetProperty("idempotencyKey").GetString());
        Assert.Equal(ClientMessageId, root.GetProperty("clientMessageId").GetString());
    }

    [Fact]
    public async Task CreateRequestAsync_ReplayOk_ReturnsExistingRequest()
    {
        var handler = new StubHandler(HttpStatusCode.OK, DetailJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);
        var request = new CreateSupportRequestRequest(
            SupportTopic.Booking,
            "Не могу отменить запись",
            ClientMessageId,
            "support-key");

        // Повтор по ключу отвечает 200 тем же обращением: клиент обязан разобрать его как успех.
        var detail = await api.CreateRequestAsync(request);

        Assert.Equal(RequestId, detail.Id);
        Assert.Equal(SupportTopic.Booking, detail.Topic);
    }

    [Fact]
    public async Task SendMessageAsync_ReplayOk_ReturnsExistingMessage()
    {
        var handler = new StubHandler(HttpStatusCode.OK, MessageJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);

        var message = await api.SendMessageAsync(
            RequestId,
            new SendSupportMessageRequest("Отправляю чек", ClientMessageId));

        Assert.Equal(MessageId, message.Id);
        Assert.Equal("Отправляю чек", message.Body);
    }

    [Fact]
    public async Task GetRequestAsync_ById_ReadsConversation()
    {
        var handler = new StubHandler(HttpStatusCode.OK, DetailJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);

        var detail = await api.GetRequestAsync(RequestId);

        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal($"/api/v1/support/requests/{RequestId:D}", handler.LastRequestUri!.AbsolutePath);
        Assert.Equal(RequestId, detail.Id);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, detail.Status);
        Assert.Single(detail.Messages);
    }

    [Fact]
    public async Task SendMessageAsync_Request_SendsBodyAndIdempotencyKey()
    {
        var handler = new StubHandler(HttpStatusCode.Created, MessageJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);
        var request = new SendSupportMessageRequest("Отправляю чек", ClientMessageId);

        var message = await api.SendMessageAsync(RequestId, request);

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal(
            $"/api/v1/support/requests/{RequestId:D}/messages",
            handler.LastRequestUri!.AbsolutePath);

        using (var document = JsonDocument.Parse(handler.LastBody!))
        {
            var root = document.RootElement;

            Assert.Equal("Отправляю чек", root.GetProperty("body").GetString());
            Assert.Equal(ClientMessageId, root.GetProperty("clientMessageId").GetString());
            Assert.False(root.TryGetProperty("message", out _));
        }

        Assert.Equal(MessageId, message.Id);
        Assert.Equal(SupportMessageSender.Customer, message.Sender);
        Assert.Equal("Отправляю чек", message.Body);
    }

    [Fact]
    public async Task MarkReadAsync_NoContent_PostsWithoutBody()
    {
        // 204 без тела: клиент не должен пытаться читать содержимое.
        var handler = new StubHandler(HttpStatusCode.NoContent, body: null);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);

        await api.MarkReadAsync(RequestId);

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal(
            $"/api/v1/support/requests/{RequestId:D}/read",
            handler.LastRequestUri!.AbsolutePath);
        Assert.Null(handler.LastBody);
    }

    [Fact]
    public async Task GetUnreadCountAsync_Response_ReturnsCount()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{"unreadCount":3}""");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);

        var count = await api.GetUnreadCountAsync();

        Assert.Equal(3, count);
        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal("/api/v1/support/unread-count", handler.LastRequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task GetUnreadCountAsync_NegativeCount_Throws()
    {
        // Отрицательного счётчика быть не может: это нарушение контракта, а не «ноль».
        var handler = new StubHandler(HttpStatusCode.OK, """{"unreadCount":-1}""");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);

        await Assert.ThrowsAsync<InvalidOperationException>(() => api.GetUnreadCountAsync());
    }

    [Fact]
    public async Task CreateRequestAsync_AlreadyActive_ThrowsWithStatusAndCode()
    {
        const string problemJson = """
            {
              "title": "Conflict",
              "status": 409,
              "detail": "The user already has an active support request.",
              "errorCodes": ["support.request.alreadyActive"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);
        var request = new CreateSupportRequestRequest(
            SupportTopic.Account,
            "Не приходит письмо",
            ClientMessageId);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.CreateRequestAsync(request));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains(ApiErrorCodes.Support.AlreadyActive, exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task GetRequestAsync_NotFound_ThrowsWithStatusAndCode()
    {
        const string problemJson = """
            {
              "title": "Not Found",
              "status": 404,
              "detail": "The support request was not found.",
              "errorCodes": ["support.request.notFound"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.NotFound, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SupportApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.GetRequestAsync(RequestId));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Contains(ApiErrorCodes.Support.NotFound, exception.ErrorCodes, StringComparer.Ordinal);
    }

    /// <summary>
    /// Ответ детали обращения: одно сообщение клиента, обращение ждёт поддержку.
    /// </summary>
    private static string DetailJson() => $$"""
        {
          "id": "{{RequestId:D}}",
          "topic": "Booking",
          "status": "AwaitingSupport",
          "hasUnread": true,
          "createdAt": "2026-12-10T10:00:00+00:00",
          "lastMessageAt": "2026-12-10T10:05:00+00:00",
          "closedAt": null,
          "messages": [
            {
              "id": "{{MessageId:D}}",
              "sender": "Customer",
              "body": "Не могу отменить запись",
              "createdAt": "2026-12-10T10:05:00+00:00"
            }
          ]
        }
        """;

    /// <summary>
    /// Ответ создания/отправки сообщения: одно сообщение клиента.
    /// </summary>
    private static string MessageJson() => $$"""
        {
          "id": "{{MessageId:D}}",
          "sender": "Customer",
          "body": "Отправляю чек",
          "createdAt": "2026-12-10T10:05:00+00:00"
        }
        """;

    /// <summary>
    /// Страница истории: закрытое обращение с ответом поддержки.
    /// </summary>
    private static string SummaryPageJson() => $$"""
        {
          "items": [
            {
              "id": "{{RequestId:D}}",
              "topic": "Payment",
              "status": "Closed",
              "createdAt": "2026-12-01T10:00:00+00:00",
              "lastMessageAt": "2026-12-02T10:00:00+00:00",
              "closedAt": "2026-12-02T11:00:00+00:00",
              "lastMessagePreview": "Оплата прошла",
              "lastMessageSender": "Operator"
            }
          ],
          "nextCursor": "next-1"
        }
        """;

    /// <summary>
    /// Разбирает строку запроса вручную: <see cref="Uri"/> раскрывает только безопасные символы.
    /// </summary>
    private static Dictionary<string, string> QueryParameters(Uri uri)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=', StringComparison.Ordinal);
            var name = separator < 0 ? pair : pair[..separator];
            var value = separator < 0 ? string.Empty : pair[(separator + 1)..];

            parameters[Uri.UnescapeDataString(name)] = Uri.UnescapeDataString(value);
        }

        return parameters;
    }

    /// <summary>
    /// Подменённый обработчик: отдаёт заданный ответ и запоминает метод, адрес и тело.
    /// </summary>
    private sealed class StubHandler(
        HttpStatusCode statusCode,
        string? body,
        string contentType = "application/json") : HttpMessageHandler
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
