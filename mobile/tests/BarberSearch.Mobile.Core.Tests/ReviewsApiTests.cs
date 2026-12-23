using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using BarberSearch.Contracts.Reviews.CreateReview;
using BarberSearch.Contracts.Reviews.UpdateReview;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Reviews;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки клиента отзывов: создание, «мои отзывы», правка, удаление и коды ошибок.
/// </summary>
/// <remarks>
/// <para>
/// Отзыв создаётся скрытым и уходит на модерацию, поэтому клиенту нужен только идентификатор
/// из ответа. Сеть подменяется <see cref="HttpMessageHandler"/>: тест не поднимает бэкенд,
/// но проходит через настоящий <see cref="HttpClient"/> и настоящие настройки JSON.
/// </para>
/// <para>
/// Курсор пагинации непрозрачен: клиент не разбирает его, но обязан передать обратно
/// без потерь, поэтому адрес проверяется и как экранированная строка, и после декодирования.
/// Ответ <c>204</c> собирается без содержимого: клиент не должен читать у него JSON.
/// </para>
/// </remarks>
public sealed class ReviewsApiTests
{
    private static readonly Guid BookingId = Guid.Parse("9e100000-0000-4000-8000-0000000000c1");
    private static readonly Guid ReviewId = Guid.Parse("9e100000-0000-4000-8000-0000000000c2");
    private static readonly Guid BarberId = Guid.Parse("9e100000-0000-4000-8000-0000000000c3");

    /// <summary>
    /// Начало визита из ответа: 15 ноября 2026, 01:30 по поясу салона.
    /// </summary>
    private static readonly DateTimeOffset VisitStart = new(2026, 11, 14, 22, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task CreateReviewAsync_WithText_SendsBookingIdRatingAndText()
    {
        var handler = new StubHandler(HttpStatusCode.Created, CreatedJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        var id = await api.CreateReviewAsync(BookingId, 5, "Отличная стрижка");

        Assert.Equal(ReviewId, id);
        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/reviews", handler.LastRequestUri!.AbsolutePath);

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        // Автор и мастер в запросе не передаются: их выводит сервер из токена и брони.
        Assert.Equal(BookingId.ToString("D"), root.GetProperty("bookingId").GetString());
        Assert.Equal(5, root.GetProperty("rating").GetInt32());
        Assert.Equal("Отличная стрижка", root.GetProperty("text").GetString());

        var parsed = JsonSerializer.Deserialize<CreateReviewRequest>(handler.LastBody!, ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Equal(BookingId, parsed.BookingId);
        Assert.Equal(5, parsed.Rating);
        Assert.Equal("Отличная стрижка", parsed.Text);
    }

    [Fact]
    public async Task CreateReviewAsync_EmptyText_SendsNull()
    {
        var handler = new StubHandler(HttpStatusCode.Created, CreatedJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        await api.CreateReviewAsync(BookingId, 4, null);

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        // Пустой комментарий уходит как null, а не пустой строкой: сервер различает их
        // и не должен получить «отзыв с пустым текстом» вместо «отзыва без текста».
        Assert.Equal(JsonValueKind.Null, root.GetProperty("text").ValueKind);

        var parsed = JsonSerializer.Deserialize<CreateReviewRequest>(handler.LastBody!, ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Null(parsed.Text);
    }

    [Fact]
    public async Task CreateReviewAsync_WithIdempotencyKey_SendsKeyInBody()
    {
        var handler = new StubHandler(HttpStatusCode.Created, CreatedJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        await api.CreateReviewAsync(BookingId, 5, null, default, "review-key");

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        Assert.Equal("review-key", root.GetProperty("idempotencyKey").GetString());

        var parsed = JsonSerializer.Deserialize<CreateReviewRequest>(
            handler.LastBody!,
            ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Equal("review-key", parsed.IdempotencyKey);
    }

    [Fact]
    public async Task CreateReviewAsync_WithoutKey_KeepsPreviousRequestShape()
    {
        var handler = new StubHandler(HttpStatusCode.Created, CreatedJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        await api.CreateReviewAsync(BookingId, 4, "Текст");

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        Assert.Equal(JsonValueKind.Null, root.GetProperty("idempotencyKey").ValueKind);
    }

    [Fact]
    public async Task CreateReviewAsync_ReplayedOk_ParsesSameId()
    {
        var handler = new StubHandler(HttpStatusCode.OK, CreatedJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        // Повтор с тем же ключом сервер отвечает 200 с тем же id: это успех, а не ошибка.
        var id = await api.CreateReviewAsync(BookingId, 5, "Отличная стрижка", default, "review-key");

        Assert.Equal(ReviewId, id);
    }

    [Fact]
    public async Task CreateReviewAsync_Created_ParsesId()
    {
        var handler = new StubHandler(HttpStatusCode.Created, CreatedJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        var id = await api.CreateReviewAsync(BookingId, 3, null);

        // Идентификатор генерирует домен: клиент показывает успех только по непустому Guid.
        Assert.Equal(ReviewId, id);
        Assert.NotEqual(Guid.Empty, id);
    }

    [Fact]
    public async Task CreateReviewAsync_Conflict_ThrowsWithCode()
    {
        const string problemJson = """
            {
              "title": "Conflict",
              "status": 409,
              "detail": "A review for this booking already exists.",
              "errorCodes": ["review.add.uniqueViolation"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.CreateReviewAsync(BookingId, 5, "Повтор"));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);

        // Один отзыв на бронь: по этому коду экран говорит «второй оставить нельзя»,
        // английский detail контрактом не является.
        Assert.Contains("review.add.uniqueViolation", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task CreateReviewAsync_Forbidden_ThrowsWithStatus()
    {
        const string problemJson = """
            {
              "title": "Forbidden",
              "status": 403,
              "detail": "Only the customer of the booking can leave a review.",
              "errorCodes": ["auth.forbidden"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Forbidden, problemJson);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.CreateReviewAsync(BookingId, 5, null));

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
    }

    [Fact]
    public async Task CreateReviewAsync_EmptyCreatedBody_Throws()
    {
        var handler = new StubHandler(HttpStatusCode.Created, "{}");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        // 201 без id — нарушение контракта: показывать успех при пустом Guid нельзя,
        // иначе экран закроется, а отзыва в списке не будет.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => api.CreateReviewAsync(BookingId, 5, "Отличная стрижка"));
    }

    [Fact]
    public async Task GetMyReviewsAsync_FirstPage_SendsPageSizeWithoutCursor()
    {
        var handler = new StubHandler(HttpStatusCode.OK, MyReviewsJson("null"));
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        await api.GetMyReviewsAsync(null, 10);

        var uri = handler.LastRequestUri!;

        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal("/api/v1/reviews/mine", uri.AbsolutePath);

        // Отсутствие курсора — это первая страница; пустая строка была бы невалидным курсором.
        Assert.Equal("?pageSize=10", uri.Query);
        Assert.DoesNotContain("cursor=", uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetMyReviewsAsync_CursorWithReservedCharacters_IsUrlEscaped()
    {
        const string cursor = "abc+/=def";

        var handler = new StubHandler(HttpStatusCode.OK, MyReviewsJson("null"));
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        await api.GetMyReviewsAsync(cursor, 10);

        var query = handler.LastRequestUri!.Query;

        Assert.Contains("pageSize=10", query, StringComparison.Ordinal);

        var cursorParameter = query
            .Split('&')
            .Single(part => part.StartsWith("cursor=", StringComparison.Ordinal));
        var escaped = cursorParameter["cursor=".Length..];

        // Курсор непрозрачен и может содержать символы, недопустимые в адресе: «+», «/» и «=»
        // обязаны уехать экранированными, иначе сервер получит другой курсор.
        Assert.Equal("abc%2B%2F%3Ddef", escaped);
        Assert.Equal(cursor, WebUtility.UrlDecode(escaped));
    }

    [Fact]
    public async Task GetMyReviewsAsync_SingleReview_ParsesVisitAndStatus()
    {
        var handler = new StubHandler(HttpStatusCode.OK, MyReviewsJson("null"));
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        var page = await api.GetMyReviewsAsync(null, 10);

        var item = Assert.Single(page.Items);

        // Скрытый отзыв обязан приехать со своим контекстом визита: именно из него строится
        // строка «когда, услуга, салон, цена», а без неё список не подписать.
        Assert.Equal(ReviewId, item.Id);
        Assert.Equal(4, item.Rating);
        Assert.Null(item.Text);
        Assert.False(item.IsPublished);
        Assert.Equal(BarberId, item.Barber.Id);
        Assert.Equal("Иван Мастер", item.Barber.DisplayName);
        Assert.Equal(BookingId, item.Visit.BookingId);
        Assert.Equal(VisitStart, item.Visit.StartAt);
        Assert.Equal("Europe/Moscow", item.Visit.TimeZoneId);
        Assert.Equal(2400m, item.Visit.Price);
        Assert.Equal("Стрижка", item.Visit.ServiceName);
        Assert.Equal("Салон «Тест»", item.Visit.SalonName);

        // null — последняя страница: клиент не должен просить следующую по пустому курсору.
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task GetMyReviewsAsync_MorePages_ParsesNextCursor()
    {
        var handler = new StubHandler(HttpStatusCode.OK, MyReviewsJson("\"next-page\""));
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        var page = await api.GetMyReviewsAsync(null, 10);

        // Ненулевой курсор — единственный признак, что список можно догрузить.
        Assert.Equal("next-page", page.NextCursor);
    }

    [Fact]
    public async Task UpdateReviewAsync_ChangedReview_SendsPutAndParsesStatus()
    {
        const string updatedJson = """
            {
              "isPublished": false,
              "updatedAt": "2026-11-15T10:15:00+00:00"
            }
            """;

        var handler = new StubHandler(HttpStatusCode.OK, updatedJson);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        var updated = await api.UpdateReviewAsync(ReviewId, 4, null);

        Assert.Equal(HttpMethod.Put, handler.LastMethod);
        Assert.Equal($"/api/v1/reviews/{ReviewId:D}", handler.LastRequestUri!.AbsolutePath);

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        Assert.Equal(4, root.GetProperty("rating").GetInt32());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("text").ValueKind);

        var parsed = JsonSerializer.Deserialize<UpdateReviewRequest>(handler.LastBody!, ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Equal(4, parsed.Rating);
        Assert.Null(parsed.Text);

        // Сервер сам решает, вернулся ли отзыв на модерацию: клиент показывает его ответ,
        // иначе строка «Опубликован» врала бы до перезагрузки кабинета.
        Assert.False(updated.IsPublished);
        Assert.Equal(new DateTimeOffset(2026, 11, 15, 10, 15, 0, TimeSpan.Zero), updated.UpdatedAt);
    }

    [Fact]
    public async Task UpdateReviewAsync_WithExpectedUpdatedAt_SendsVersionInBody()
    {
        const string updatedJson = """
            {
              "isPublished": true,
              "updatedAt": "2026-12-23T10:15:00+00:00"
            }
            """;

        var version = new DateTimeOffset(2026, 12, 23, 13, 15, 0, TimeSpan.FromHours(3));
        var handler = new StubHandler(HttpStatusCode.OK, updatedJson);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        await api.UpdateReviewAsync(ReviewId, 5, "Отличная стрижка", expectedUpdatedAt: version);

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        // Версия — последний необязательный параметр: именованный аргумент не требует
        // передавать токен отмены, а старые вызовы без версии продолжают компилироваться.
        Assert.True(root.TryGetProperty("expectedUpdatedAt", out var expected));
        Assert.Equal(version, expected.GetDateTimeOffset());

        // На провод версия уходит в UTC: сервер сравнивает инстанты, а не смещения.
        Assert.Equal(TimeSpan.Zero, expected.GetDateTimeOffset().Offset);
        Assert.Equal(5, root.GetProperty("rating").GetInt32());
        Assert.Equal("Отличная стрижка", root.GetProperty("text").GetString());

        var parsed = JsonSerializer.Deserialize<UpdateReviewRequest>(handler.LastBody!, ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Equal(version, parsed.ExpectedUpdatedAt);
        Assert.Equal(TimeSpan.Zero, parsed.ExpectedUpdatedAt.GetValueOrDefault().Offset);
    }

    [Fact]
    public async Task UpdateReviewAsync_WithoutExpectedUpdatedAt_KeepsPreviousBody()
    {
        const string updatedJson = """
            {
              "isPublished": false,
              "updatedAt": "2026-12-23T10:15:00+00:00"
            }
            """;

        var handler = new StubHandler(HttpStatusCode.OK, updatedJson);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        // Прежний позиционный вызов с токеном отмены: версия не передаётся.
        await api.UpdateReviewAsync(ReviewId, 4, null, CancellationToken.None);

        using var document = JsonDocument.Parse(handler.LastBody!);
        var root = document.RootElement;

        // Без версии тело совпадает с этапом 2: expectedUpdatedAt нет вовсе, а не null.
        Assert.False(root.TryGetProperty("expectedUpdatedAt", out _));
        Assert.Equal(JsonValueKind.Null, root.GetProperty("text").ValueKind);
    }

    [Fact]
    public async Task UpdateReviewAsync_ConflictWithCurrent_ParsesSnapshot()
    {
        const string problemJson = """
            {
              "status": 409,
              "title": "Conflict",
              "detail": "The review was changed.",
              "errorCodes": ["review.update.concurrencyConflict"],
              "current": {
                "resource": "reviews",
                "id": "9e100000-0000-4000-8000-0000000000c2",
                "updatedAt": "2026-12-23T10:15:00+00:00",
                "data": {
                  "id": "9e100000-0000-4000-8000-0000000000c2",
                  "rating": 5,
                  "text": "Уже исправлено"
                }
              }
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.UpdateReviewAsync(
                ReviewId,
                4,
                null,
                expectedUpdatedAt: new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero)));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("review.update.concurrencyConflict", exception.ErrorCodes, StringComparer.Ordinal);

        // Снимок лежит рядом с кодами, а не вместо них: по коду выбирается ветка, по
        // снимку синхронизация сравнивает присланное с актуальным состоянием.
        var current = exception.Current.GetValueOrDefault();

        Assert.Equal(JsonValueKind.Object, current.ValueKind);
        Assert.Equal("reviews", current.GetProperty("resource").GetString());
        Assert.Equal(5, current.GetProperty("data").GetProperty("rating").GetInt32());
        Assert.Equal("Уже исправлено", current.GetProperty("data").GetProperty("text").GetString());
    }

    [Fact]
    public async Task UpdateReviewAsync_ConflictWithoutCurrent_LeavesCurrentNull()
    {
        const string problemJson = """
            {
              "status": 409,
              "title": "Conflict",
              "detail": "The review was changed.",
              "errorCodes": ["review.update.concurrencyConflict"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.UpdateReviewAsync(ReviewId, 4, null));

        // Ответ старого сервера: снимка нет, код конфликта разобран как раньше.
        Assert.Null(exception.Current);
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("review.update.concurrencyConflict", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task UpdateReviewAsync_ConflictWithInvalidCurrent_KeepsErrorCodes()
    {
        const string problemJson = """
            {
              "status": 409,
              "title": "Conflict",
              "detail": "The review was changed.",
              "errorCodes": ["review.update.concurrencyConflict"],
              "current": "not-a-snapshot"
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.UpdateReviewAsync(ReviewId, 4, null));

        // Невалидное расширение — не снимок, но и не повод потерять коды ошибок: иначе
        // конфликт этапа 2 перестал бы опознаваться.
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("review.update.concurrencyConflict", exception.ErrorCodes, StringComparer.Ordinal);
        Assert.Null(exception.Current);
    }

    [Fact]
    public async Task DeleteReviewAsync_ExistingReview_SendsDelete()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        // 204 без тела — успех: читать нечего, отзыв уже удалён.
        await api.DeleteReviewAsync(ReviewId);

        Assert.Equal(HttpMethod.Delete, handler.LastMethod);
        Assert.Equal($"/api/v1/reviews/{ReviewId:D}", handler.LastRequestUri!.AbsolutePath);
        Assert.True(string.IsNullOrEmpty(handler.LastBody));
    }

    [Fact]
    public async Task DeleteReviewAsync_WithExpectedUpdatedAt_SendsQueryVersion()
    {
        var version = new DateTimeOffset(2026, 12, 23, 10, 15, 0, TimeSpan.Zero);
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        await api.DeleteReviewAsync(ReviewId, expectedUpdatedAt: version);

        Assert.Equal(HttpMethod.Delete, handler.LastMethod);
        Assert.Equal($"/api/v1/reviews/{ReviewId:D}", handler.LastRequestUri!.AbsolutePath);

        // Версия уходит query-параметром: тело у DELETE не вводится, его могут срезать прокси.
        var query = handler.LastRequestUri.Query;

        Assert.StartsWith("?expectedUpdatedAt=", query, StringComparison.Ordinal);
        Assert.True(string.IsNullOrEmpty(handler.LastBody));

        // «+» смещения обязан быть экранирован: в строке запроса он иначе стал бы пробелом.
        Assert.DoesNotContain("+", query, StringComparison.Ordinal);
        Assert.Equal(version, ParseQueryMoment(handler.LastRequestUri));
    }

    [Fact]
    public async Task DeleteReviewAsync_WithoutExpectedUpdatedAt_KeepsPreviousUrl()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        // Прежний позиционный вызов: без версии параметр не добавляется вовсе.
        await api.DeleteReviewAsync(ReviewId, CancellationToken.None);

        Assert.Equal(string.Empty, handler.LastRequestUri!.Query);
    }

    [Fact]
    public async Task DeleteReviewAsync_ConflictWithCurrent_ParsesSnapshot()
    {
        const string problemJson = """
            {
              "status": 409,
              "title": "Conflict",
              "detail": "The review was changed.",
              "errorCodes": ["review.delete.concurrencyConflict"],
              "current": {
                "resource": "reviews",
                "id": "9e100000-0000-4000-8000-0000000000c2",
                "updatedAt": "2026-12-23T10:15:00+00:00",
                "data": {
                  "id": "9e100000-0000-4000-8000-0000000000c2",
                  "rating": 4,
                  "text": null
                }
              }
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.DeleteReviewAsync(
                ReviewId,
                expectedUpdatedAt: new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero)));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("review.delete.concurrencyConflict", exception.ErrorCodes, StringComparer.Ordinal);

        var current = exception.Current.GetValueOrDefault();

        Assert.Equal("reviews", current.GetProperty("resource").GetString());
        Assert.Equal(4, current.GetProperty("data").GetProperty("rating").GetInt32());
    }

    [Fact]
    public async Task DeleteReviewAsync_NotFound_ThrowsWithStatusAndCode()
    {
        const string problemJson = """
            {
              "title": "Not Found",
              "status": 404,
              "errorCodes": ["review.notFound"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.NotFound, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new ReviewsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.DeleteReviewAsync(ReviewId));

        // Чужой или уже удалённый отзыв: экран должен убрать строку, а не показать «удалено».
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Contains("review.notFound", exception.ErrorCodes, StringComparer.Ordinal);
    }

    private static string CreatedJson() => $$"""{"id":"{{ReviewId:D}}"}""";

    /// <summary>
    /// Читает версию из query-параметра удаления.
    /// </summary>
    /// <remarks>
    /// Значение декодируется и разбирается как ISO 8601 с исходным смещением: сервер получает
    /// тот же инстант, что пришёл в <c>updatedAt</c>, а не настенное время устройства.
    /// </remarks>
    private static DateTimeOffset ParseQueryMoment(Uri uri)
    {
        const string prefix = "?expectedUpdatedAt=";

        Assert.StartsWith(prefix, uri.Query, StringComparison.Ordinal);

        return DateTimeOffset.Parse(
            Uri.UnescapeDataString(uri.Query[prefix.Length..]),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind);
    }

    /// <summary>
    /// Ответ «мои отзывы»: один скрытый отзыв с контекстом визита.
    /// </summary>
    /// <param name="nextCursor">JSON-значение курсора следующей страницы: строка либо <c>null</c>.</param>
    private static string MyReviewsJson(string nextCursor) => $$"""
        {
          "items": [
            {
              "id": "{{ReviewId:D}}",
              "rating": 4,
              "text": null,
              "isPublished": false,
              "createdAt": "2026-11-15T10:00:00+00:00",
              "updatedAt": "2026-11-15T10:00:00+00:00",
              "barber": {
                "id": "{{BarberId:D}}",
                "displayName": "Иван Мастер"
              },
              "visit": {
                "bookingId": "{{BookingId:D}}",
                "startAt": "2026-11-14T22:30:00+00:00",
                "timeZoneId": "Europe/Moscow",
                "price": 2400,
                "serviceName": "Стрижка",
                "salonName": "Салон «Тест»"
              }
            }
          ],
          "nextCursor": {{nextCursor}}
        }
        """;

    /// <summary>
    /// Подменённый обработчик: отдаёт заданный ответ и запоминает метод, адрес и тело.
    /// </summary>
    /// <remarks>
    /// Тело ответа необязательно: у <c>204</c> содержимого нет, и клиент не должен его читать.
    /// </remarks>
    private sealed class StubHandler(HttpStatusCode statusCode, string? body = null, string contentType = "application/json")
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
