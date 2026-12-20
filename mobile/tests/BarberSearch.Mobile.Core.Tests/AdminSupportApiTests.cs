using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки HTTP-клиента админской очереди обращений: список с фильтром и курсором,
/// карточка, ответ, прочтение, закрытие и переоткрытие.
/// </summary>
/// <remarks>
/// Сеть подменяется <see cref="HttpMessageHandler"/>: тест проходит через настоящий
/// <see cref="HttpClient"/> и настоящие настройки JSON, не поднимая бэкенд. Курсор
/// непрозрачен, поэтому проверяется и экранированный адрес, и декодированное значение.
/// Тела запросов сверяются с контрактами бэкенда, а не с локальной копией полей.
/// </remarks>
public sealed class AdminSupportApiTests
{
    private static readonly Guid RequestId = Guid.Parse("9e400000-0000-4000-8000-0000000000a1");
    private static readonly Guid MessageId = Guid.Parse("9e400000-0000-4000-8000-0000000000a2");
    private static readonly Guid CustomerId = Guid.Parse("9e400000-0000-4000-8000-0000000000a3");
    private static readonly Guid AuthorId = Guid.Parse("9e400000-0000-4000-8000-0000000000a4");
    private static readonly Guid BookingId = Guid.Parse("9e400000-0000-4000-8000-0000000000a5");
    private const string ClientMessageId = "0123456789abcdef0123456789abcdef";

    [Theory]
    [InlineData(AdminSupportFilter.Awaiting, "awaiting")]
    [InlineData(AdminSupportFilter.Waiting, "waiting")]
    [InlineData(AdminSupportFilter.Closed, "closed")]
    [InlineData(AdminSupportFilter.All, "all")]
    public async Task GetRequestsAsync_EachFilter_SendsStatusAndPageSizeWithoutCursor(
        AdminSupportFilter filter,
        string expectedStatus)
    {
        var handler = new StubHandler(HttpStatusCode.OK, RequestsPageJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        await api.GetRequestsAsync(filter, cursor: null, pageSize: 20);

        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal("/api/v1/admin/support/requests", handler.LastRequestUri!.AbsolutePath);
        Assert.Equal($"?status={expectedStatus}&pageSize=20", handler.LastRequestUri.Query);
    }

    [Fact]
    public async Task GetRequestsAsync_CursorWithReservedCharacters_IsEscaped()
    {
        const string cursor = "abc+/=def";

        var handler = new StubHandler(HttpStatusCode.OK, RequestsPageJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        await api.GetRequestsAsync(AdminSupportFilter.All, cursor, pageSize: 10);

        var query = handler.LastRequestUri!.Query;

        Assert.Contains("status=all", query, StringComparison.Ordinal);
        Assert.Contains("pageSize=10", query, StringComparison.Ordinal);

        var cursorParameter = query
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Single(part => part.StartsWith("cursor=", StringComparison.Ordinal));
        var escaped = cursorParameter["cursor=".Length..];

        // Курсор может содержать символы, недопустимые в адресе: «+», «/» и «=» обязаны
        // уехать экранированными, иначе сервер получит другой курсор.
        Assert.Equal("abc%2B%2F%3Ddef", escaped);
        Assert.Equal(cursor, Uri.UnescapeDataString(escaped));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GetRequestsAsync_BlankCursor_OmitsCursorParameter(string? cursor)
    {
        var handler = new StubHandler(HttpStatusCode.OK, RequestsPageJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        await api.GetRequestsAsync(AdminSupportFilter.Awaiting, cursor, pageSize: 20);

        // Отсутствие курсора — первая страница; пустая строка была бы невалидным курсором.
        Assert.DoesNotContain("cursor=", handler.LastRequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetRequestsAsync_CommaDecimalCulture_StillWritesInvariantPageSize()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var handler = new StubHandler(HttpStatusCode.OK, RequestsPageJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            await api.GetRequestsAsync(AdminSupportFilter.Awaiting, cursor: null, pageSize: 100);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }

        // Размер страницы — целое без разделителей и дробной части: адрес одинаков на любом
        // телефоне независимо от выбранной в настройках культуры.
        Assert.Equal("?status=awaiting&pageSize=100", handler.LastRequestUri!.Query);
    }

    [Fact]
    public async Task GetRequestsAsync_Page_DeserialisesSummaryAndCustomer()
    {
        var handler = new StubHandler(HttpStatusCode.OK, RequestsPageJson(nextCursor: "\"next-1\""));
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        var page = await api.GetRequestsAsync(AdminSupportFilter.Awaiting, cursor: null, pageSize: 20);

        Assert.Equal("next-1", page.NextCursor);

        var item = Assert.Single(page.Items);

        Assert.Equal(RequestId, item.Id);
        Assert.Equal(SupportTopic.Payment, item.Topic);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, item.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero), item.CreatedAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 9, 30, 0, TimeSpan.Zero), item.LastMessageAt);
        Assert.True(item.HasUnread);
        Assert.Equal("Не могу отменить запись", item.LastMessagePreview);
        Assert.Equal(SupportMessageSender.Customer, item.LastMessageSender);
        Assert.Equal(CustomerId, item.Customer.Id);
        Assert.Equal("eva@example.com", item.Customer.Email);
        Assert.Equal("Ева Клиентова", item.Customer.FullName);
        Assert.Equal(UserRole.Customer, item.Customer.Role);
    }

    [Fact]
    public async Task GetRequestAsync_ById_ReadsCustomerBookingsAndMessages()
    {
        var handler = new StubHandler(HttpStatusCode.OK, DetailJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        var detail = await api.GetRequestAsync(RequestId);

        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal($"/api/v1/admin/support/requests/{RequestId:D}", handler.LastRequestUri!.AbsolutePath);
        Assert.Equal(RequestId, detail.Id);
        Assert.Equal(SupportTopic.Booking, detail.Topic);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, detail.Status);
        Assert.True(detail.HasUnread);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero), detail.CreatedAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 10, 5, 0, TimeSpan.Zero), detail.LastMessageAt);
        Assert.Null(detail.ClosedAt);
        Assert.Equal(CustomerId, detail.Customer.Id);
        Assert.Equal("eva@example.com", detail.Customer.Email);
        Assert.Equal("Ева Клиентова", detail.Customer.FullName);
        Assert.Equal(UserRole.Customer, detail.Customer.Role);
        Assert.True(detail.Customer.IsActive);
        Assert.True(detail.Customer.IsEmailVerified);
        Assert.Equal(new DateTimeOffset(2026, 1, 15, 8, 0, 0, TimeSpan.Zero), detail.Customer.CreatedAt);

        var booking = Assert.Single(detail.RecentBookings);

        Assert.Equal(BookingId, booking.Id);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero), booking.StartAt);
        Assert.Equal(BookingStatus.Confirmed, booking.Status);
        Assert.Equal("Стрижка", booking.ServiceName);
        Assert.Equal("Игорь Мастер", booking.BarberName);
        Assert.Equal("Салон на Тверской", booking.SalonName);
        Assert.Equal("Europe/Moscow", booking.SalonTimeZoneId);

        var message = Assert.Single(detail.Messages);

        Assert.Equal(MessageId, message.Id);
        Assert.Equal(SupportMessageSender.Customer, message.Sender);
        Assert.Equal("Не могу отменить запись", message.Body);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 10, 5, 0, TimeSpan.Zero), message.CreatedAt);
        Assert.Null(message.Author);
    }

    [Fact]
    public async Task SendMessageAsync_BodyAndClientMessageId_SendsJsonAndParsesOperatorMessage()
    {
        var handler = new StubHandler(HttpStatusCode.Created, MessageJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        var message = await api.SendMessageAsync(RequestId, "Проверяю оплату", ClientMessageId);

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal(
            $"/api/v1/admin/support/requests/{RequestId:D}/messages",
            handler.LastRequestUri!.AbsolutePath);

        using (var document = JsonDocument.Parse(handler.LastBody!))
        {
            var root = document.RootElement;

            Assert.Equal("Проверяю оплату", root.GetProperty("body").GetString());
            Assert.Equal(ClientMessageId, root.GetProperty("clientMessageId").GetString());
        }

        var sent = JsonSerializer.Deserialize<SendSupportMessageRequest>(
            handler.LastBody!,
            ApiJson.Options);

        Assert.NotNull(sent);
        Assert.Equal("Проверяю оплату", sent.Body);
        Assert.Equal(ClientMessageId, sent.ClientMessageId);
        Assert.Equal(MessageId, message.Id);
        Assert.Equal(SupportMessageSender.Operator, message.Sender);
        Assert.Equal("Проверяю оплату", message.Body);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 10, 6, 0, TimeSpan.Zero), message.CreatedAt);

        var author = Assert.IsType<AdminSupportMessageAuthorResponse>(message.Author);

        Assert.Equal(AuthorId, author.Id);
        Assert.Equal("admin@example.com", author.Email);
        Assert.Equal("Админ Поддержки", author.FullName);
        Assert.Equal(UserRole.Admin, author.Role);
    }

    [Fact]
    public async Task MarkReadAsync_NoContent_PostsWithoutBody()
    {
        // 204 без тела: клиент не должен пытаться читать содержимое.
        var handler = new StubHandler(HttpStatusCode.NoContent, body: null);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        await api.MarkReadAsync(RequestId);

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal(
            $"/api/v1/admin/support/requests/{RequestId:D}/read",
            handler.LastRequestUri!.AbsolutePath);
        Assert.Null(handler.LastBody);
    }

    [Fact]
    public async Task CloseRequestAsync_Success_PostsWithoutBodyAndParsesClosedDetail()
    {
        var handler = new StubHandler(HttpStatusCode.OK, DetailJson(closed: true));
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        var detail = await api.CloseRequestAsync(RequestId);

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal(
            $"/api/v1/admin/support/requests/{RequestId:D}/close",
            handler.LastRequestUri!.AbsolutePath);
        Assert.Null(handler.LastBody);
        Assert.Equal(RequestId, detail.Id);
        Assert.Equal(SupportRequestStatus.Closed, detail.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 11, 0, 0, TimeSpan.Zero), detail.ClosedAt);
        Assert.False(detail.HasUnread);
    }

    [Fact]
    public async Task ReopenRequestAsync_Success_PostsWithoutBodyAndParsesActiveDetail()
    {
        var handler = new StubHandler(HttpStatusCode.OK, DetailJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        var detail = await api.ReopenRequestAsync(RequestId);

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal(
            $"/api/v1/admin/support/requests/{RequestId:D}/reopen",
            handler.LastRequestUri!.AbsolutePath);
        Assert.Null(handler.LastBody);
        Assert.Equal(RequestId, detail.Id);
        Assert.Equal(SupportRequestStatus.AwaitingSupport, detail.Status);
        Assert.Null(detail.ClosedAt);
    }

    [Theory]
    [InlineData("list")]
    [InlineData("detail")]
    [InlineData("message")]
    [InlineData("close")]
    [InlineData("reopen")]
    public async Task ParsingMethods_NullJson_ThrowInvalidOperationException(string method)
    {
        // Литерал null разбирается в null, и только защита контракта не даёт вернуть пустой
        // результат вместо ответа сервера.
        var handler = new StubHandler(HttpStatusCode.OK, "null");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        Func<Task> act = method switch
        {
            "list" => () => api.GetRequestsAsync(AdminSupportFilter.Awaiting, cursor: null, pageSize: 20),
            "detail" => () => api.GetRequestAsync(RequestId),
            "message" => () => api.SendMessageAsync(RequestId, "Текст", ClientMessageId),
            "close" => () => api.CloseRequestAsync(RequestId),
            _ => () => api.ReopenRequestAsync(RequestId),
        };

        await Assert.ThrowsAsync<InvalidOperationException>(act);
    }

    [Fact]
    public async Task GetRequestsAsync_EmptyBody_ThrowsJsonException()
    {
        // Пустое тело — не JSON-значение null: чтение падает на разборе ещё до проверки на
        // null, как у остальных клиентов; контракт защищает именно разобранный null.
        var handler = new StubHandler(HttpStatusCode.OK, string.Empty);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        await Assert.ThrowsAsync<JsonException>(
            () => api.GetRequestsAsync(AdminSupportFilter.Awaiting, cursor: null, pageSize: 20));
    }

    [Fact]
    public async Task GetRequestsAsync_Forbidden_ThrowsWithStatusAndCode()
    {
        const string problemJson = """
            {
              "title": "Forbidden",
              "status": 403,
              "detail": "The administrator role is required.",
              "errorCodes": ["auth.forbidden"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Forbidden, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.GetRequestsAsync(AdminSupportFilter.Awaiting, cursor: null, pageSize: 20));

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.Contains("auth.forbidden", exception.ErrorCodes, StringComparer.Ordinal);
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
        var api = new AdminSupportApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.GetRequestAsync(RequestId));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Contains("support.request.notFound", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task SendMessageAsync_Closed_ThrowsWithStatusAndCode()
    {
        const string problemJson = """
            {
              "title": "Conflict",
              "status": 409,
              "detail": "The support request is closed.",
              "errorCodes": ["support.request.closed"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.SendMessageAsync(RequestId, "Проверяю оплату", ClientMessageId));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("support.request.closed", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task MarkReadAsync_NotFound_ThrowsWithStatusAndCode()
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
        var api = new AdminSupportApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.MarkReadAsync(RequestId));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Contains("support.request.notFound", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task CloseRequestAsync_InvalidStatus_ThrowsWithStatusAndCode()
    {
        const string problemJson = """
            {
              "title": "Conflict",
              "status": 409,
              "detail": "The support request cannot be closed in its current status.",
              "errorCodes": ["support.request.invalidStatus"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.CloseRequestAsync(RequestId));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("support.request.invalidStatus", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ReopenRequestAsync_InvalidStatus_ThrowsWithStatusAndCode()
    {
        const string problemJson = """
            {
              "title": "Conflict",
              "status": 409,
              "detail": "The support request cannot be reopened in its current status.",
              "errorCodes": ["support.request.invalidStatus"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new AdminSupportApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.ReopenRequestAsync(RequestId));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("support.request.invalidStatus", exception.ErrorCodes, StringComparer.Ordinal);
    }

    /// <summary>
    /// Ответ очереди: одно обращение, ждущее ответа поддержки, с минимальным контактом клиента.
    /// </summary>
    /// <param name="nextCursor">JSON-значение курсора следующей страницы: строка либо <c>null</c>.</param>
    private static string RequestsPageJson(string nextCursor = "null") => $$"""
        {
          "items": [
            {
              "id": "{{RequestId:D}}",
              "topic": "Payment",
              "status": "AwaitingSupport",
              "createdAt": "2026-12-10T10:00:00+00:00",
              "lastMessageAt": "2026-12-11T09:30:00+00:00",
              "hasUnread": true,
              "lastMessagePreview": "Не могу отменить запись",
              "lastMessageSender": "Customer",
              "customer": {
                "id": "{{CustomerId:D}}",
                "email": "eva@example.com",
                "fullName": "Ева Клиентова",
                "role": "Customer"
              }
            }
          ],
          "nextCursor": {{nextCursor}}
        }
        """;

    /// <summary>
    /// Ответ карточки: обращение с клиентом, последней бронью и одним сообщением клиента.
    /// </summary>
    /// <param name="closed">Закрытое обращение либо активное.</param>
    private static string DetailJson(bool closed = false)
    {
        var status = closed ? "Closed" : "AwaitingSupport";
        var unread = closed ? "false" : "true";
        var closedAt = closed ? "\"2026-12-10T11:00:00+00:00\"" : "null";

        return $$"""
            {
              "id": "{{RequestId:D}}",
              "topic": "Booking",
              "status": "{{status}}",
              "hasUnread": {{unread}},
              "createdAt": "2026-12-10T10:00:00+00:00",
              "lastMessageAt": "2026-12-10T10:05:00+00:00",
              "closedAt": {{closedAt}},
              "customer": {
                "id": "{{CustomerId:D}}",
                "email": "eva@example.com",
                "fullName": "Ева Клиентова",
                "role": "Customer",
                "isActive": true,
                "isEmailVerified": true,
                "createdAt": "2026-01-15T08:00:00+00:00"
              },
              "recentBookings": [
                {
                  "id": "{{BookingId:D}}",
                  "startAt": "2026-12-12T09:00:00+00:00",
                  "status": "Confirmed",
                  "serviceName": "Стрижка",
                  "barberName": "Игорь Мастер",
                  "salonName": "Салон на Тверской",
                  "salonTimeZoneId": "Europe/Moscow"
                }
              ],
              "messages": [
                {
                  "id": "{{MessageId:D}}",
                  "sender": "Customer",
                  "body": "Не могу отменить запись",
                  "createdAt": "2026-12-10T10:05:00+00:00",
                  "author": null
                }
              ]
            }
            """;
    }

    /// <summary>
    /// Ответ отправки сообщения: ответ оператора с автором-администратором.
    /// </summary>
    private static string MessageJson() => $$"""
        {
          "id": "{{MessageId:D}}",
          "sender": "Operator",
          "body": "Проверяю оплату",
          "createdAt": "2026-12-10T10:06:00+00:00",
          "author": {
            "id": "{{AuthorId:D}}",
            "email": "admin@example.com",
            "fullName": "Админ Поддержки",
            "role": "Admin"
          }
        }
        """;

    /// <summary>
    /// Подменённый обработчик: отдаёт заданный ответ и запоминает метод, адрес и тело.
    /// </summary>
    private sealed class StubHandler(
        HttpStatusCode statusCode,
        string? body = null,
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
