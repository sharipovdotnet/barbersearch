using System.Globalization;
using System.Net;
using System.Text;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.HairServices;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки HTTP-клиента: разбор успешной страницы и ошибки сервера.
/// </summary>
/// <remarks>
/// Сеть подменяется <see cref="HttpMessageHandler"/>: тест не поднимает бэкенд, но проходит
/// через настоящий <see cref="HttpClient"/> и настоящие настройки JSON.
/// </remarks>
public sealed class BarberSearchApiTests
{
    private static readonly Guid BarberProfileId = Guid.Parse("9e100000-0000-4000-8000-000000000001");
    private static readonly Guid SalonId = Guid.Parse("9e100000-0000-4000-8000-000000000002");
    private static readonly Guid HairServiceId = Guid.Parse("9e100000-0000-4000-8000-000000000003");
    private static readonly Guid BarberServiceId = Guid.Parse("9e100000-0000-4000-8000-000000000004");
    private static readonly Guid SpecializationId = Guid.Parse("9e100000-0000-4000-8000-000000000009");
    private static readonly Guid SalonDirectoryId = Guid.Parse("9e100000-0000-4000-8000-0000000000f1");

    private const string BarberProfileJson = """
        {
          "id": "9e100000-0000-4000-8000-000000000001",
          "userId": "9e100000-0000-4000-8000-000000000005",
          "avatarUrl": null,
          "displayName": "Тимур Мастеров",
          "grade": "SeniorBarber",
          "bio": "Стригу с 2015 года.",
          "yearsOfExperience": 11,
          "languages": ["Ru"],
          "certificatesAndTraining": [],
          "rating": 4.8,
          "reviewsCount": 12,
          "achievements": [],
          "paymentMethods": ["Cash"],
          "communicationFormat": [],
          "goodies": [],
          "latePolicy": "До 10 минут.",
          "isActive": true,
          "isVerified": true,
          "services": [
            {
              "barberServiceId": "9e100000-0000-4000-8000-000000000004",
              "hairServiceId": "9e100000-0000-4000-8000-000000000003",
              "name": "E2E Стрижка",
              "category": "Haircut",
              "defaultDurationMinutes": 40,
              "price": 2400,
              "durationMinutes": 45,
              "isActive": true
            },
            {
              "barberServiceId": "9e100000-0000-4000-8000-000000000006",
              "hairServiceId": "9e100000-0000-4000-8000-000000000007",
              "name": "Скрытая услуга",
              "category": "Beard",
              "defaultDurationMinutes": 30,
              "price": 1000,
              "durationMinutes": 30,
              "isActive": false
            }
          ],
          "salons": [
            {
              "id": "9e100000-0000-4000-8000-000000000008",
              "salonId": "9e100000-0000-4000-8000-000000000002",
              "name": "E2E Studio",
              "address": "Ленина, 1",
              "city": "Москва",
              "country": "Россия",
              "timeZoneId": "Europe/Moscow",
              "kind": "Salon",
              "isPrimary": true,
              "workingSchedules": []
            }
          ],
          "specializations": [],
          "additionalServices": [],
          "photos": []
        }
        """;

    private const string SlotsJson = """
        {
          "barberProfileId": "9e100000-0000-4000-8000-000000000001",
          "salonId": "9e100000-0000-4000-8000-000000000002",
          "barberServiceId": "9e100000-0000-4000-8000-000000000004",
          "hairServiceId": "9e100000-0000-4000-8000-000000000003",
          "date": "2026-11-15",
          "timeZoneId": "Europe/Moscow",
          "dayStart": "2026-11-14T21:00:00+00:00",
          "dayEnd": "2026-11-15T21:00:00+00:00",
          "durationMinutes": 45,
          "isWorkingDay": true,
          "slots": [
            { "startAt": "2026-11-15T15:30:00+00:00", "endAt": "2026-11-15T16:15:00+00:00" }
          ]
        }
        """;

    private const string SearchPageJson = """
        {
          "items": [
            {
              "id": "0199d3b4-1f2c-7cc5-9c1a-2b3c4d5e6f70",
              "displayName": "Алиса",
              "grade": "SeniorBarber",
              "yearsOfExperience": 7,
              "languages": ["Ru"],
              "rating": 4.5,
              "reviewsCount": 12,
              "isVerified": true,
              "primarySalonId": "0199d3b4-1f2c-7cc5-9c1a-2b3c4d5e6f71",
              "primarySalonName": "Барбершоп на Ленина",
              "city": "Тюмень",
              "primaryPlaceKind": "Salon",
              "additionalServices": ["борода"],
              "avatarUrl": null,
              "distanceKm": 1.2
            }
          ],
          "nextCursor": null
        }
        """;

    private const string ReviewsPageJson = """
        {
          "items": [
            {
              "id": "9e100000-0000-4000-8000-0000000000a1",
              "barberProfileId": "9e100000-0000-4000-8000-000000000001",
              "userId": "9e100000-0000-4000-8000-0000000000a2",
              "bookingId": "9e100000-0000-4000-8000-0000000000a3",
              "rating": 5,
              "text": null,
              "isPublished": true,
              "createdAt": "2026-11-14T22:30:00+00:00",
              "updatedAt": "2026-11-14T22:30:00+00:00"
            }
          ],
          "nextCursor": null
        }
        """;

    [Fact]
    public async Task SearchBarbersAsync_SendsFiltersAndParsesPage()
    {
        var handler = new StubHandler(HttpStatusCode.OK, SearchPageJson, "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var page = await api.SearchBarbersAsync(
            new BarberSearchFilters
            {
                City = "Тюмень",
                Date = new DateOnly(2026, 11, 20),
                Time = new TimeOnly(14, 30),
                SpecializationId = SpecializationId,
                HairServiceId = HairServiceId,
                SalonType = SalonType.BeautySalon,
                AdditionalService = "борода",
                Latitude = 56.8389,
                Longitude = 60.6057,
            },
            pageSize: 10);

        var barber = Assert.Single(page.Items);
        Assert.Equal("Алиса", barber.DisplayName);
        Assert.Equal(4.5m, barber.Rating);
        Assert.Equal(1.2, barber.DistanceKm);
        Assert.Null(page.NextCursor);

        var query = Uri.UnescapeDataString(handler.LastRequestUri!.Query);
        Assert.Contains("city=Тюмень", query, StringComparison.Ordinal);
        Assert.Contains("date=2026-11-20", query, StringComparison.Ordinal);
        Assert.Contains("time=14:30", query, StringComparison.Ordinal);
        Assert.Contains(string.Concat("specializationId=", SpecializationId.ToString("D")), query, StringComparison.Ordinal);
        Assert.Contains(string.Concat("hairServiceId=", HairServiceId.ToString("D")), query, StringComparison.Ordinal);
        Assert.Contains("salonType=BeautySalon", query, StringComparison.Ordinal);
        Assert.Contains("additionalService=борода", query, StringComparison.Ordinal);
        Assert.Contains("latitude=56.8389", query, StringComparison.Ordinal);
        Assert.Contains("longitude=60.6057", query, StringComparison.Ordinal);
        Assert.Contains("pageSize=10", query, StringComparison.Ordinal);

        // Язык из поиска убран: параметр не должен вернуться даже по привычке.
        Assert.DoesNotContain("language", query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SearchBarbersAsync_WithoutSalonType_DoesNotSendParameter()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{"items":[],"nextCursor":null}""", "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        await api.SearchBarbersAsync(BarberSearchFilters.Empty);

        // «Любой тип» — это отсутствие фильтра: пустой salonType сервер отверг бы кодом
        // barberSearch.salonType.invalid, поэтому параметр не передаётся вовсе.
        Assert.DoesNotContain("salonType", handler.LastRequestUri!.Query, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("/api/v1/barbers", handler.LastRequestUri.AbsolutePath);
    }

    [Fact]
    public async Task SearchBarbersAsync_WithoutTime_DoesNotSendParameter()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{"items":[],"nextCursor":null}""", "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        await api.SearchBarbersAsync(new BarberSearchFilters { Date = new DateOnly(2026, 11, 20) });

        // Время необязательно: без него сервер не отсекает занятых, и параметра в адресе нет.
        Assert.DoesNotContain("time", handler.LastRequestUri!.Query, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("date=2026-11-20", handler.LastRequestUri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SearchBarbersAsync_TimeIgnoresCurrentCulture()
    {
        var previous = CultureInfo.CurrentCulture;

        try
        {
            // Русская локаль не должна превратить «09:05» в «9:05» или двенадцатичасовую форму.
            CultureInfo.CurrentCulture = new CultureInfo("ru-RU");

            var handler = new StubHandler(HttpStatusCode.OK, """{"items":[],"nextCursor":null}""", "application/json");
            using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
            var api = new BarberSearchApi(httpClient);

            await api.SearchBarbersAsync(new BarberSearchFilters
            {
                Date = new DateOnly(2026, 11, 20),
                Time = new TimeOnly(9, 5),
            });

            var query = handler.LastRequestUri!.Query;

            Assert.Contains("time=09:05", query, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task SearchBarbersAsync_CoordinatesIgnoreCurrentCulture()
    {
        var previous = CultureInfo.CurrentCulture;

        try
        {
            // Телефон с русской локалью не должен отправить «56,8389»: сервер ответил бы 400.
            CultureInfo.CurrentCulture = new CultureInfo("ru-RU");

            var handler = new StubHandler(HttpStatusCode.OK, """{"items":[],"nextCursor":null}""", "application/json");
            using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
            var api = new BarberSearchApi(httpClient);

            await api.SearchBarbersAsync(new BarberSearchFilters
            {
                Latitude = 56.8389,
                Longitude = 60.6057,
            });

            var query = handler.LastRequestUri!.Query;

            Assert.Contains("latitude=56.8389", query, StringComparison.Ordinal);
            Assert.Contains("longitude=60.6057", query, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task SearchBarbersAsync_TurnsProblemDetailsIntoException()
    {
        const string problemJson = """
            {
              "title": "One or more validation errors occurred.",
              "status": 400,
              "detail": "Город слишком длинный.",
              "errorCodes": ["barberSearch.city.tooLong"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.BadRequest, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.SearchBarbersAsync(new BarberSearchFilters { City = "Тюмень" }));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal("Город слишком длинный.", exception.Message);
        Assert.Contains("barberSearch.city.tooLong", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task SearchBarbersAsync_KeepsStatusCode_WhenBodyIsNotProblemDetails()
    {
        var handler = new StubHandler(HttpStatusCode.BadGateway, "<html>Bad gateway</html>", "text/html");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.SearchBarbersAsync(BarberSearchFilters.Empty));

        Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
        Assert.Empty(exception.ErrorCodes);
    }

    [Fact]
    public async Task SearchBarbersAsync_OmitsEmptyFilters()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{"items":[],"nextCursor":null}""", "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var page = await api.SearchBarbersAsync(new BarberSearchFilters { City = "   " });

        Assert.Empty(page.Items);
        Assert.Equal("/api/v1/barbers", handler.LastRequestUri!.AbsolutePath);
        Assert.Equal(string.Empty, handler.LastRequestUri.Query);
    }

    [Fact]
    public async Task GetBarberProfileAsync_ParsesNestedServicesAndSalons()
    {
        var handler = new StubHandler(HttpStatusCode.OK, BarberProfileJson, "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var profile = await api.GetBarberProfileAsync(BarberProfileId);

        Assert.Equal("Тимур Мастеров", profile.DisplayName);
        Assert.Equal(2, profile.Services.Count);

        var active = profile.Services[0];
        Assert.Equal(BarberServiceId, active.BarberServiceId);
        Assert.Equal(HairServiceId, active.HairServiceId);
        Assert.Equal(2400m, active.Price);
        Assert.Equal(45, active.DurationMinutes);
        Assert.True(active.IsActive);

        // Выключенная услуга приходит в карточке вместе с активными: фильтрует экран.
        Assert.False(profile.Services[1].IsActive);

        var salon = Assert.Single(profile.Salons);
        Assert.Equal(SalonId, salon.SalonId);
        Assert.Equal("Europe/Moscow", salon.TimeZoneId);
        Assert.True(salon.IsPrimary);

        Assert.Equal(string.Concat("/api/v1/barbers/", BarberProfileId.ToString("D")), handler.LastRequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task GetBarberProfileAsync_NotFound_TurnsProblemDetailsIntoException()
    {
        const string problemJson = """
            {
              "title": "Not Found",
              "status": 404,
              "detail": "Barber profile was not found.",
              "errorCodes": ["barberProfile.notFound"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.NotFound, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.GetBarberProfileAsync(BarberProfileId));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Contains("barberProfile.notFound", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task GetSlotsAsync_SendsSalonDateAndFilters()
    {
        var handler = new StubHandler(HttpStatusCode.OK, SlotsJson, "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var slots = await api.GetSlotsAsync(
            BarberProfileId,
            new DateOnly(2026, 11, 15),
            HairServiceId,
            SalonId);

        var query = Uri.UnescapeDataString(handler.LastRequestUri!.Query);

        Assert.Equal(
            string.Concat("/api/v1/barbers/", BarberProfileId.ToString("D"), "/slots"),
            handler.LastRequestUri.AbsolutePath);
        Assert.Contains("date=2026-11-15", query, StringComparison.Ordinal);
        Assert.Contains(string.Concat("hairServiceId=", HairServiceId.ToString("D")), query, StringComparison.Ordinal);
        Assert.Contains(string.Concat("salonId=", SalonId.ToString("D")), query, StringComparison.Ordinal);

        Assert.Equal(45, slots.DurationMinutes);
        Assert.Equal("Europe/Moscow", slots.TimeZoneId);
        Assert.Equal(BarberServiceId, slots.BarberServiceId);
        Assert.Equal(new DateOnly(2026, 11, 15), slots.Date);
        Assert.Single(slots.Slots);
    }

    [Fact]
    public async Task GetSlotsAsync_EmptySlots_ParsesAsEmptyList()
    {
        const string emptyJson = """
            {
              "barberProfileId": "9e100000-0000-4000-8000-000000000001",
              "salonId": "9e100000-0000-4000-8000-000000000002",
              "barberServiceId": null,
              "hairServiceId": null,
              "date": "2026-11-16",
              "timeZoneId": "Europe/Moscow",
              "dayStart": "2026-11-15T21:00:00+00:00",
              "dayEnd": "2026-11-16T21:00:00+00:00",
              "durationMinutes": 30,
              "isWorkingDay": true,
              "slots": []
            }
            """;

        var handler = new StubHandler(HttpStatusCode.OK, emptyJson, "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var slots = await api.GetSlotsAsync(BarberProfileId, new DateOnly(2026, 11, 16), null, null);

        Assert.Empty(slots.Slots);
        Assert.Null(slots.BarberServiceId);
    }

    [Fact]
    public async Task GetReviewsAsync_SendsProfilePageSizeAndEscapedCursor()
    {
        var handler = new StubHandler(HttpStatusCode.OK, ReviewsPageJson, "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        const string cursor = "next&page=2";

        await api.GetReviewsAsync(BarberProfileId, cursor, pageSize: 10);

        Assert.Equal("/api/v1/reviews", handler.LastRequestUri!.AbsolutePath);

        var query = Uri.UnescapeDataString(handler.LastRequestUri.Query);

        Assert.Contains(
            string.Concat("barberProfileId=", BarberProfileId.ToString("D")),
            query,
            StringComparison.Ordinal);
        Assert.Contains("pageSize=10", query, StringComparison.Ordinal);
        Assert.Contains(string.Concat("cursor=", cursor), query, StringComparison.Ordinal);

        // Курсор непрозрачен и уходит как есть, но query-разделители в нём экранируются:
        // без EscapeDataString «next&page=2» распалось бы на два параметра.
        Assert.Contains("cursor=next%26page%3D2", handler.LastRequestUri.Query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GetReviewsAsync_EmptyCursor_OmitsCursorParameter(string? cursor)
    {
        var handler = new StubHandler(HttpStatusCode.OK, ReviewsPageJson, "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        await api.GetReviewsAsync(BarberProfileId, cursor);

        // Пустой курсор — это первая страница: параметр не передаётся вовсе, иначе сервер
        // ответил бы кодом review.cursor.invalid.
        Assert.DoesNotContain("cursor=", handler.LastRequestUri!.Query, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("/api/v1/reviews", handler.LastRequestUri.AbsolutePath);
    }

    [Fact]
    public async Task GetReviewsAsync_NullTextAndNoNextCursor_ParsesPage()
    {
        var handler = new StubHandler(HttpStatusCode.OK, ReviewsPageJson, "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var page = await api.GetReviewsAsync(BarberProfileId);

        var review = Assert.Single(page.Items);

        Assert.Equal(5, review.Rating);
        Assert.Null(review.Text);
        Assert.Equal(
            new DateTimeOffset(2026, 11, 14, 22, 30, 0, TimeSpan.Zero),
            review.CreatedAt);

        // nextCursor = null — последняя страница; клиент не придумывает ему замену.
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task GetReviewsAsync_ProblemDetails_MapsStatusAndErrorCodes()
    {
        const string problemJson = """
            {
              "title": "Bad Request",
              "status": 400,
              "detail": "Курсор не разобран.",
              "errorCodes": ["review.cursor.invalid"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.BadRequest, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.GetReviewsAsync(BarberProfileId, "broken"));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal("Курсор не разобран.", exception.Message);
        Assert.Contains("review.cursor.invalid", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task GetReviewsAsync_TooManyRequests_ThrowsRateLimitStatus()
    {
        const string problemJson = """
            {
              "title": "Too Many Requests",
              "status": 429,
              "detail": "Слишком много запросов.",
              "errorCodes": ["rateLimit.exceeded"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.TooManyRequests, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.GetReviewsAsync(BarberProfileId));

        // Секция отзывов ветвится по коду состояния: 429 — «подождите минуту», а не общая ошибка.
        Assert.Equal(HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.Contains("rateLimit.exceeded", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task GetSpecializationsAsync_ParsesBareArray()
    {
        const string json = """
            [
              {
                "id": "9e100000-0000-4000-8000-000000000009",
                "name": "Классика",
                "description": null
              }
            ]
            """;

        var handler = new StubHandler(HttpStatusCode.OK, json, "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var items = await api.GetSpecializationsAsync();

        var specialization = Assert.Single(items);
        Assert.Equal(SpecializationId, specialization.Id);
        Assert.Equal("Классика", specialization.Name);
        Assert.Null(specialization.Description);
        Assert.Equal("/api/v1/specializations", handler.LastRequestUri!.AbsolutePath);
        Assert.Equal(string.Empty, handler.LastRequestUri.Query);
    }

    [Fact]
    public async Task GetHairServicesAsync_ParsesBareArray()
    {
        const string json = """
            [
              {
                "id": "9e100000-0000-4000-8000-000000000003",
                "name": "Стрижка",
                "category": "Haircut",
                "defaultDurationMinutes": 40,
                "description": "Машинкой и ножницами."
              }
            ]
            """;

        var handler = new StubHandler(HttpStatusCode.OK, json, "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var items = await api.GetHairServicesAsync();

        var service = Assert.Single(items);
        Assert.Equal(HairServiceId, service.Id);
        Assert.Equal(ServiceCategory.Haircut, service.Category);
        Assert.Equal(40, service.DefaultDurationMinutes);
        Assert.Equal("/api/v1/hair-services", handler.LastRequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task GetSpecializationsAsync_EmptyArray_ReturnsEmptyList()
    {
        var handler = new StubHandler(HttpStatusCode.OK, "[]", "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var items = await api.GetSpecializationsAsync();

        // Пустой справочник — не ошибка: экран просто скрывает свой селект.
        Assert.Empty(items);
    }

    [Fact]
    public async Task GetHairServicesAsync_ProblemDetails_TurnsIntoException()
    {
        const string problemJson = """
            {
              "title": "Internal Server Error",
              "status": 500,
              "detail": "Каталог недоступен.",
              "errorCodes": ["hairServices.get.failed"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.InternalServerError, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.GetHairServicesAsync());

        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Contains("hairServices.get.failed", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task GetCitySuggestionsAsync_SendsTrimmedEscapedQueryAndFixedLimit()
    {
        const string json = """
            [
              {
                "providerId": "fias-moscow",
                "display": "г. Москва",
                "city": "Москва",
                "region": "Москва",
                "country": "Россия",
                "latitude": 55.7558,
                "longitude": 37.6173
              }
            ]
            """;

        var handler = new StubHandler(HttpStatusCode.OK, json, "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var items = await api.GetCitySuggestionsAsync("  Екат бург  ");

        var city = Assert.Single(items);

        Assert.Equal("fias-moscow", city.ProviderId);
        Assert.Equal("г. Москва", city.Display);
        Assert.Equal("Москва", city.City);
        Assert.Equal("Москва", city.Region);
        Assert.Equal("Россия", city.Country);
        Assert.Equal(55.7558, city.Latitude);
        Assert.Equal(37.6173, city.Longitude);

        Assert.Equal("/api/v1/addresses/cities", handler.LastRequestUri!.AbsolutePath);

        // Пробелы вокруг запроса срезаны, а сам запрос уходит экранированным: иначе пробел
        // разорвал бы query-параметр, а кириллица зависела бы от кодировки HttpClient.
        var rawQuery = handler.LastRequestUri.Query;

        Assert.Contains(
            string.Concat("query=", Uri.EscapeDataString("Екат бург")),
            rawQuery,
            StringComparison.Ordinal);
        Assert.Contains("limit=8", rawQuery, StringComparison.Ordinal);
        Assert.DoesNotContain("Екат", rawQuery, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetCitySuggestionsAsync_Conflict_TurnsIntoException()
    {
        const string problemJson = """
            {
              "title": "Conflict",
              "status": 409,
              "detail": "Подсказки недоступны.",
              "errorCodes": ["addressSuggestions.unavailable"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.Conflict, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.GetCitySuggestionsAsync("Екат"));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("addressSuggestions.unavailable", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GetCitySuggestionsAsync_BlankQuery_ThrowsWithoutRequest(string? query)
    {
        var handler = new StubHandler(HttpStatusCode.OK, "[]", "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        // Пустой запрос — ошибка вызывающего: сервер ответил бы 400, и сеть для этого не нужна.
        await Assert.ThrowsAnyAsync<ArgumentException>(() => api.GetCitySuggestionsAsync(query!));

        Assert.Null(handler.LastRequestUri);
    }

    [Fact]
    public async Task SearchSalonsAsync_CityAndSearch_SendsEscapedFiltersAndParsesList()
    {
        var handler = new StubHandler(HttpStatusCode.OK, SalonDirectoryJson, "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var salons = await api.SearchSalonsAsync("  Москва  ", "Ленина 1");

        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal("/api/v1/salons", handler.LastRequestUri!.AbsolutePath);

        var rawQuery = handler.LastRequestUri.Query;

        // Фильтры тримятся и уходят экранированными: пробел внутри значения иначе разорвал бы
        // query-параметр, а кириллица зависела бы от кодировки HttpClient.
        Assert.Contains(
            string.Concat("city=", Uri.EscapeDataString("Москва")),
            rawQuery,
            StringComparison.Ordinal);
        Assert.Contains(
            string.Concat("search=", Uri.EscapeDataString("Ленина 1")),
            rawQuery,
            StringComparison.Ordinal);

        var salon = Assert.Single(salons);

        Assert.Equal(SalonDirectoryId, salon.Id);
        Assert.Equal("E2E Studio", salon.Name);
        Assert.Equal("Москва", salon.City);
        Assert.Equal("Ленина, 1", salon.Address);
        Assert.Equal("Europe/Moscow", salon.TimeZoneId);
        Assert.Equal(PlaceKind.Salon, salon.Kind);
    }

    [Fact]
    public async Task SearchSalonsAsync_NoFilters_SendsBareSalonsPath()
    {
        var handler = new StubHandler(HttpStatusCode.OK, "[]", "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var salons = await api.SearchSalonsAsync(null, "   ");

        Assert.Empty(salons);
        Assert.Equal("/api/v1/salons", handler.LastRequestUri!.AbsolutePath);

        // Пустой фильтр — это «без фильтра»: параметр не передаётся вовсе, иначе сервер
        // получил бы city= и search= как значения, а не как отсутствие условия.
        Assert.Equal(string.Empty, handler.LastRequestUri.Query);
    }

    [Fact]
    public async Task SearchSalonsAsync_NullJsonBody_ThrowsInsteadOfReturningNothing()
    {
        var handler = new StubHandler(HttpStatusCode.OK, "null", "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        await Assert.ThrowsAsync<InvalidOperationException>(() => api.SearchSalonsAsync(null, null));
    }

    [Fact]
    public async Task SearchSalonsAsync_TooManyRequests_ThrowsWithStatusAndErrorCode()
    {
        const string problemJson = """
            {
              "title": "Too Many Requests",
              "status": 429,
              "detail": "Rate limit exceeded.",
              "errorCodes": ["rateLimit.exceeded"]
            }
            """;

        var handler = new StubHandler(HttpStatusCode.TooManyRequests, problemJson, "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new BarberSearchApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.SearchSalonsAsync("Москва", null));

        Assert.Equal(HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.Contains("rateLimit.exceeded", exception.ErrorCodes, StringComparer.Ordinal);
    }

    private const string SalonDirectoryJson = """
        [
          {
            "id": "9e100000-0000-4000-8000-0000000000f1",
            "name": "E2E Studio",
            "city": "Москва",
            "address": "Ленина, 1",
            "timeZoneId": "Europe/Moscow",
            "kind": "Salon"
          }
        ]
        """;

    /// <summary>
    /// Подменённый обработчик: отдаёт заранее заданный ответ и запоминает адрес запроса.
    /// </summary>
    private sealed class StubHandler(HttpStatusCode statusCode, string body, string contentType) : HttpMessageHandler
    {
        public HttpMethod? LastMethod { get; private set; }

        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastMethod = request.Method;
            LastRequestUri = request.RequestUri;

            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, contentType)
            });
        }
    }
}
