using System.Net;
using System.Text;
using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки клиента статистики кабинета мастера: адрес запроса, период, сравнение и разбор
/// всех секций ответа.
/// </summary>
/// <remarks>
/// Сеть подменяется <see cref="HttpMessageHandler"/>: тест проходит через настоящий
/// <see cref="HttpClient"/> и настоящие настройки JSON. Даты проверяются календарными строками
/// <c>yyyy-MM-dd</c> — это локальные дни салона, а не моменты, поэтому пересчёта в UTC быть не
/// должно. Заголовки <c>X-CSRF-TOKEN</c> и <c>X-Client-Surface</c> проверяются на отсутствие:
/// первый не нужен Bearer-клиенту, второй пометил бы чтение статистики как действие клиента.
/// </remarks>
public sealed class BarberStatisticsApiTests
{
    private static readonly Guid SalonId = Guid.Parse("9e100000-0000-4000-8000-000000000002");
    private static readonly Guid BarberServiceId = Guid.Parse("9e100000-0000-4000-8000-000000000004");

    private static readonly DateOnly From = new(2026, 11, 1);
    private static readonly DateOnly To = new(2026, 11, 30);

    [Fact]
    public async Task GetAsync_PeriodAndCompare_SendsFullPathAndQuery()
    {
        var handler = new StubHandler(HttpStatusCode.OK, StatisticsJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberStatisticsApi(httpClient);

        await api.GetAsync(From, To, compare: true);

        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal("/api/v1/barber/statistics", handler.LastRequestUri!.AbsolutePath);

        var query = QueryParameters(handler.LastRequestUri);

        // Даты уходят календарными строками салона и в инвариантной культуре: русская дала бы
        // точки и другой порядок, и сервер не разобрал бы период.
        Assert.Equal("2026-11-01", query["from"]);
        Assert.Equal("2026-11-30", query["to"]);
        Assert.Equal("true", query["compare"]);

        // salonId зарезервирован, но v1 его не передаёт: фильтра по салону в экране нет.
        Assert.False(query.ContainsKey("salonId"));

        // Bearer-клиенту CSRF не нужен, а пометка поверхности превратила бы чтение в действие.
        Assert.False(handler.LastHeaders.ContainsKey("X-CSRF-TOKEN"));
        Assert.False(handler.LastHeaders.ContainsKey("X-Client-Surface"));
    }

    [Fact]
    public async Task GetAsync_CompareFalse_SendsExplicitFalse()
    {
        var handler = new StubHandler(HttpStatusCode.OK, StatisticsJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberStatisticsApi(httpClient);

        await api.GetAsync(From, To, compare: false);

        // Сравнение передаётся всегда явно: серверный default не должен решать за экран.
        Assert.Equal("false", QueryParameters(handler.LastRequestUri!)["compare"]);
    }

    [Fact]
    public async Task GetAsync_FullResponse_ParsesEverySection()
    {
        var handler = new StubHandler(HttpStatusCode.OK, StatisticsJson());
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberStatisticsApi(httpClient);

        var statistics = await api.GetAsync(From, To, compare: true);

        var period = statistics.Period;
        var periodPrevious = period.Previous;

        Assert.Equal(From, period.From);
        Assert.Equal(To, period.To);
        Assert.Equal(30, period.Days);
        Assert.Equal("Asia/Yekaterinburg", period.TimeZone);
        Assert.NotNull(periodPrevious);
        Assert.Equal(new DateOnly(2026, 10, 2), periodPrevious.From);
        Assert.Equal(new DateOnly(2026, 10, 31), periodPrevious.To);
        Assert.Equal(
            new DateTimeOffset(2026, 12, 1, 9, 15, 0, TimeSpan.FromHours(5)),
            statistics.GeneratedAt);
        Assert.Equal("RUB", statistics.Currency);

        var overview = statistics.Overview;
        var overviewPrevious = overview.Previous;
        var noShow = overview.NoShow;

        Assert.Equal(47, overview.Visits);
        Assert.Equal(58400m, overview.Turnover);
        Assert.Equal<decimal?>(1242.55m, overview.AverageCheck);
        Assert.Equal(52, overview.BookingsCreated);
        Assert.Equal(2, overview.Cancellations);
        Assert.Equal(3, noShow.Count);
        Assert.Equal(50, noShow.Sample);
        Assert.Equal<decimal?>(0.06m, noShow.Rate);
        Assert.NotNull(overviewPrevious);
        Assert.Equal(42, overviewPrevious.Visits);
        Assert.Equal(54000m, overviewPrevious.Turnover);
        Assert.Equal<decimal?>(1285.71m, overviewPrevious.AverageCheck);
        Assert.Equal(46, overviewPrevious.BookingsCreated);
        Assert.Equal(4, overviewPrevious.Cancellations);
        Assert.Equal(5, overviewPrevious.NoShow.Count);
        Assert.Equal(47, overviewPrevious.NoShow.Sample);
        Assert.Equal<decimal?>(0.106m, overviewPrevious.NoShow.Rate);

        // Ряд динамики разбирается вместе с остальными секциями, хотя мобильный UI его не читает.
        Assert.Equal("day", statistics.Series.Granularity);

        var point = Assert.Single(statistics.Series.Points);

        Assert.Equal(new DateOnly(2026, 11, 1), point.Date);
        Assert.Equal(3, point.Created);
        Assert.Equal(2, point.Completed);

        Assert.Equal(2, statistics.Weekdays.Count);

        var monday = statistics.Weekdays[0];

        Assert.Equal(1, monday.Weekday);
        Assert.Equal(8, monday.Visits);
        Assert.Equal(5, monday.Occurrences);
        Assert.Equal<decimal?>(1.6m, monday.Average);

        var tuesday = statistics.Weekdays[1];

        Assert.Equal(2, tuesday.Weekday);
        Assert.Null(tuesday.Average);

        var clients = statistics.Clients;
        var clientsPrevious = clients.Previous;

        Assert.Equal(41, clients.WithVisit);
        Assert.Equal(15, clients.New);
        Assert.Equal(26, clients.Returning);
        Assert.Equal(9, clients.GuestVisits);
        Assert.Equal<decimal?>(0.634m, clients.ReturnRate);
        Assert.NotNull(clientsPrevious);
        Assert.Equal(38, clientsPrevious.WithVisit);
        Assert.Equal(12, clientsPrevious.New);
        Assert.Equal(26, clientsPrevious.Returning);
        Assert.Equal(7, clientsPrevious.GuestVisits);
        Assert.Equal<decimal?>(0.684m, clientsPrevious.ReturnRate);

        var service = Assert.Single(statistics.Services.Rows);
        var otherServices = statistics.Services.Other;

        Assert.Equal(BarberServiceId, service.BarberServiceId);
        Assert.Equal("Стрижка", service.Name);
        Assert.Equal(21, service.Visits);
        Assert.Equal(26000m, service.Turnover);
        Assert.NotNull(otherServices);
        Assert.Equal(26, otherServices.Visits);
        Assert.Equal(32400m, otherServices.Turnover);

        var salon = Assert.Single(statistics.Salons);

        Assert.Equal(SalonId, salon.SalonId);
        Assert.Equal("Барбершоп на Ленина", salon.Name);
        Assert.Equal(47, salon.Visits);
        Assert.Equal(58400m, salon.Turnover);

        var quality = statistics.Quality;

        Assert.Equal<decimal?>(4.8m, quality.Rating);
        Assert.Equal(26, quality.ReviewsCount);
        Assert.Equal(4, quality.NewReviews);
        Assert.Equal(1, quality.PendingReviews);

        var attention = statistics.Attention;

        Assert.Equal(3, attention.UnclosedVisits);
        Assert.Equal<DateTimeOffset?>(
            new DateTimeOffset(2026, 11, 27, 14, 0, 0, TimeSpan.FromHours(5)),
            attention.OldestStartAt);
    }

    [Fact]
    public async Task GetAsync_Unauthorized_ThrowsTerminalFailureWithErrorCode()
    {
        const string problemJson = """
            {
              "title": "Unauthorized",
              "status": 401,
              "detail": "Authentication is required.",
              "errorCodes": ["auth.unauthorized"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Unauthorized, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberStatisticsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.GetAsync(From, To, compare: true));

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.Contains("auth.unauthorized", exception.ErrorCodes, StringComparer.Ordinal);

        // 401 окончателен: повтор того же запроса вернёт тот же отказ, сессию завершает экран.
        Assert.Equal(ApiFailureKind.Terminal, ApiFailureClassifier.Classify(exception));
    }

    [Fact]
    public async Task GetAsync_Forbidden_ThrowsTerminalFailureWithErrorCode()
    {
        const string problemJson = """
            {
              "title": "Forbidden",
              "status": 403,
              "detail": "The barber role is required.",
              "errorCodes": ["auth.forbidden"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Forbidden, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberStatisticsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.GetAsync(From, To, compare: true));

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.Contains("auth.forbidden", exception.ErrorCodes, StringComparer.Ordinal);
        Assert.Equal(ApiFailureKind.Terminal, ApiFailureClassifier.Classify(exception));
    }

    [Fact]
    public async Task GetAsync_PeriodRejected_ThrowsTerminalFailureWithPeriodCode()
    {
        const string problemJson = """
            {
              "title": "Bad Request",
              "status": 400,
              "detail": "The period is invalid.",
              "errorCodes": ["barber.statistics.period"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.BadRequest, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberStatisticsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.GetAsync(From, To, compare: false));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Contains("barber.statistics.period", exception.ErrorCodes, StringComparer.Ordinal);

        // Кривой период не повторяется: тот же запрос получит тот же 400.
        Assert.Equal(ApiFailureKind.Terminal, ApiFailureClassifier.Classify(exception));
    }

    [Fact]
    public async Task GetAsync_EmptyBody_ThrowsInsteadOfReturningEmptyStatistics()
    {
        // Полностью нулевая длина падает на разборе JSON, до проверки на null в клиенте.
        var handler = new StubHandler(HttpStatusCode.OK, string.Empty);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberStatisticsApi(httpClient);

        await Assert.ThrowsAsync<JsonException>(() => api.GetAsync(From, To, compare: true));
    }

    [Fact]
    public async Task GetAsync_NullJsonBody_ThrowsInvalidOperationException()
    {
        // Литерал null разбирается в null, и только здесь срабатывает защита контракта:
        // показывать нули вместо ответа сервера нельзя.
        var handler = new StubHandler(HttpStatusCode.OK, "null");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberStatisticsApi(httpClient);

        await Assert.ThrowsAsync<InvalidOperationException>(() => api.GetAsync(From, To, compare: true));
    }

    private static string StatisticsJson() => $$"""
        {
          "period": {
            "from": "2026-11-01",
            "to": "2026-11-30",
            "days": 30,
            "timeZone": "Asia/Yekaterinburg",
            "previous": { "from": "2026-10-02", "to": "2026-10-31" }
          },
          "generatedAt": "2026-12-01T09:15:00+05:00",
          "currency": "RUB",
          "overview": {
            "visits": 47,
            "turnover": 58400,
            "averageCheck": 1242.55,
            "bookingsCreated": 52,
            "cancellations": 2,
            "noShow": { "count": 3, "sample": 50, "rate": 0.06 },
            "previous": {
              "visits": 42,
              "turnover": 54000,
              "averageCheck": 1285.71,
              "bookingsCreated": 46,
              "cancellations": 4,
              "noShow": { "count": 5, "sample": 47, "rate": 0.106 }
            }
          },
          "series": {
            "granularity": "day",
            "points": [
              { "date": "2026-11-01", "created": 3, "completed": 2 }
            ]
          },
          "weekdays": [
            { "weekday": 1, "visits": 8, "occurrences": 5, "average": 1.6 },
            { "weekday": 2, "visits": 6, "occurrences": 4, "average": null }
          ],
          "clients": {
            "withVisit": 41,
            "new": 15,
            "returning": 26,
            "guestVisits": 9,
            "returnRate": 0.634,
            "previous": {
              "withVisit": 38,
              "new": 12,
              "returning": 26,
              "guestVisits": 7,
              "returnRate": 0.684
            }
          },
          "services": {
            "rows": [
              {
                "barberServiceId": "{{BarberServiceId:D}}",
                "name": "Стрижка",
                "visits": 21,
                "turnover": 26000
              }
            ],
            "other": { "visits": 26, "turnover": 32400 }
          },
          "salons": [
            {
              "salonId": "{{SalonId:D}}",
              "name": "Барбершоп на Ленина",
              "visits": 47,
              "turnover": 58400
            }
          ],
          "quality": { "rating": 4.8, "reviewsCount": 26, "newReviews": 4, "pendingReviews": 1 },
          "attention": { "unclosedVisits": 3, "oldestStartAt": "2026-11-27T14:00:00+05:00" }
        }
        """;

    /// <summary>
    /// Разбирает строку запроса вручную: <see cref="Uri"/> раскрывает не все символы.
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
    /// Подменённый обработчик: отдаёт заданный ответ и запоминает метод, адрес, заголовки и тело.
    /// </summary>
    private sealed class StubHandler(
        HttpStatusCode statusCode,
        string? body = null,
        string contentType = "application/json")
        : HttpMessageHandler
    {
        public HttpMethod? LastMethod { get; private set; }

        public Uri? LastRequestUri { get; private set; }

        public Dictionary<string, string> LastHeaders { get; private set; } =
            new(StringComparer.Ordinal);

        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastMethod = request.Method;
            LastRequestUri = request.RequestUri;
            LastHeaders = request.Headers.ToDictionary(
                header => header.Key,
                header => string.Join(",", header.Value),
                StringComparer.Ordinal);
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
