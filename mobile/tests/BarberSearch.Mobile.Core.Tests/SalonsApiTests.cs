using System.Net;
using System.Text;
using System.Text.Json;
using BarberSearch.Contracts.Salons.AddSalonBarber;
using BarberSearch.Contracts.Salons.CreateSalon;
using BarberSearch.Contracts.Salons.GetSalonBarbers;
using BarberSearch.Contracts.Salons.UpdateSalonContactInfo;
using BarberSearch.Contracts.Salons.UpdateSalonLocation;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Salons;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки клиента салонов мастера: создание, правка адреса и контактов, состав салона.
/// </summary>
/// <remarks>
/// <para>
/// Путь <c>POST api/salons/own</c> важен: владелец берётся из токена, а не из тела, и другой
/// маршрут создал бы салон от имени администратора. Тело проверяется разбором контракта, а не
/// сравнением строки: camelCase и строковое перечисление — часть настроек <see cref="ApiJson"/>.
/// </para>
/// <para>
/// У дочерних ресурсов проверяется ещё и то, что салон и мастер попали в маршрут, а не в тело:
/// подменить чужой салон запросом нельзя. Поиск кандидатов без строки не должен добавлять
/// <c>?search=</c> — иначе сервер ответит <c>400</c> на пустой запрос. Пустой ответ состава —
/// это пустой список, а не <c>null</c>: экран должен показать «мастеров ещё нет».
/// </para>
/// </remarks>
public sealed class SalonsApiTests
{
    private static readonly Guid CreatedId = Guid.Parse("9e100000-0000-4000-8000-0000000000e1");

    private static readonly Guid SalonId = Guid.Parse("9e100000-0000-4000-8000-0000000000e2");

    private static readonly Guid BarberProfileId = Guid.Parse("9e100000-0000-4000-8000-0000000000e3");

    private static readonly Guid BarberUserId = Guid.Parse("9e100000-0000-4000-8000-0000000000e4");

    [Fact]
    public async Task CreateOwnAsync_Request_PostsToOwnPathAndParsesCreatedId()
    {
        var handler = new StubHandler(
            HttpStatusCode.Created,
            $$"""{"id":"{{CreatedId:D}}"}""");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SalonsApi(httpClient);

        var id = await api.CreateOwnAsync(CreateRequest());

        Assert.Equal(CreatedId, id);
        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/salons/own", handler.LastRequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task CreateOwnAsync_Request_SendsWholeContractBody()
    {
        var handler = new StubHandler(
            HttpStatusCode.Created,
            $$"""{"id":"{{CreatedId:D}}"}""");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SalonsApi(httpClient);

        await api.CreateOwnAsync(new CreateSalonRequest(
            "Hairo",
            "Ленина, 1",
            "Москва",
            "Россия",
            "Europe/Moscow",
            55.7558,
            37.6173,
            PostalCode: null,
            PhoneNumber: "+7 495 000-00-00",
            WebsiteUrl: "https://example.com",
            Kind: PlaceKind.RentalStudio,
            IsListed: false,
            Type: SalonType.HairdressingSalon));

        var parsed = JsonSerializer.Deserialize<CreateSalonRequest>(
            handler.LastBody!,
            ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Equal("Hairo", parsed.Name);
        Assert.Equal("Ленина, 1", parsed.Address);
        Assert.Equal("Москва", parsed.City);
        Assert.Equal("Россия", parsed.Country);
        Assert.Equal("Europe/Moscow", parsed.TimeZoneId);
        Assert.Equal(55.7558, parsed.Latitude);
        Assert.Equal(37.6173, parsed.Longitude);
        Assert.Null(parsed.PostalCode);
        Assert.Equal("+7 495 000-00-00", parsed.PhoneNumber);
        Assert.Equal("https://example.com", parsed.WebsiteUrl);
        Assert.Equal(PlaceKind.RentalStudio, parsed.Kind);
        Assert.False(parsed.IsListed);
        Assert.Equal(SalonType.HairdressingSalon, parsed.Type);

        // Тип места и торговый формат уходят именами перечислений, а не числами: числа
        // в JSON запрещены настройками.
        Assert.Contains("\"kind\":\"RentalStudio\"", handler.LastBody, StringComparison.Ordinal);
        Assert.Contains(
            "\"type\":\"HairdressingSalon\"",
            handler.LastBody,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreateOwnAsync_NullBody_Throws()
    {
        var handler = new StubHandler(HttpStatusCode.Created, "null");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SalonsApi(httpClient);

        await Assert.ThrowsAsync<InvalidOperationException>(() => api.CreateOwnAsync(CreateRequest()));
    }

    [Fact]
    public async Task CreateOwnAsync_CreatedWithoutId_Throws()
    {
        var handler = new StubHandler(HttpStatusCode.Created, "{}");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SalonsApi(httpClient);

        await Assert.ThrowsAsync<InvalidOperationException>(() => api.CreateOwnAsync(CreateRequest()));
    }

    [Fact]
    public async Task CreateOwnAsync_EmptyId_Throws()
    {
        var handler = new StubHandler(
            HttpStatusCode.Created,
            """{"id":"00000000-0000-0000-0000-000000000000"}""");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SalonsApi(httpClient);

        await Assert.ThrowsAsync<InvalidOperationException>(() => api.CreateOwnAsync(CreateRequest()));
    }

    [Fact]
    public async Task CreateOwnAsync_ValidationProblem_ParsesFieldCodes()
    {
        const string problemJson = """
            {
              "title": "Bad Request",
              "status": 400,
              "detail": "Validation failed.",
              "errorCodes": ["salon.websiteUrl", "salon.city"]
            }
            """;

        var handler = new StubHandler(
            HttpStatusCode.BadRequest,
            problemJson,
            "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SalonsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.CreateOwnAsync(CreateRequest()));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Contains("salon.websiteUrl", exception.ErrorCodes, StringComparer.Ordinal);
        Assert.Contains("salon.city", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task CreateOwnAsync_Forbidden_ParsesProfileCode()
    {
        const string problemJson = """
            {
              "title": "Forbidden",
              "status": 403,
              "detail": "The barber profile was not found.",
              "errorCodes": ["barberProfile.notFound"]
            }
            """;

        var handler = new StubHandler(
            HttpStatusCode.Forbidden,
            problemJson,
            "application/problem+json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
        var api = new SalonsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.CreateOwnAsync(CreateRequest()));

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.Contains("barberProfile.notFound", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task UpdateLocationAsync_ValidRequest_PutsToLocationPathAndSendsWholeBody()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        await api.UpdateLocationAsync(SalonId, LocationRequest());

        Assert.Equal(HttpMethod.Put, handler.LastMethod);
        Assert.Equal(
            string.Concat("/api/v1/salons/", SalonId.ToString(), "/location"),
            handler.LastRequestUri!.AbsolutePath);

        var parsed = JsonSerializer.Deserialize<UpdateSalonLocationRequest>(
            handler.LastBody!,
            ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Equal("Ленина, 1", parsed.Address);
        Assert.Equal("Москва", parsed.City);
        Assert.Equal("Россия", parsed.Country);
        Assert.Equal("Europe/Moscow", parsed.TimeZoneId);
        Assert.Equal(55.7558, parsed.Latitude);
        Assert.Equal(37.6173, parsed.Longitude);
        Assert.Equal("101000", parsed.PostalCode);
    }

    [Fact]
    public async Task UpdateLocationAsync_ValidationProblem_ThrowsWithFieldCodes()
    {
        const string problemJson = """
            {
              "title": "Bad Request",
              "status": 400,
              "detail": "Validation failed.",
              "errorCodes": ["salon.city", "salon.address"],
              "errors": { "City": ["Город обязателен."] }
            }
            """;

        var handler = new StubHandler(
            HttpStatusCode.BadRequest,
            problemJson,
            "application/problem+json");
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.UpdateLocationAsync(SalonId, LocationRequest()));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Contains("salon.city", exception.ErrorCodes, StringComparer.Ordinal);
        Assert.Contains("salon.address", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task UpdateLocationAsync_NullRequest_ThrowsWithoutRequest()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => api.UpdateLocationAsync(SalonId, null!));

        Assert.Null(handler.LastRequestUri);
    }

    [Fact]
    public async Task UpdateContactInfoAsync_ValidRequest_PutsToContactInfoPathAndSendsNulls()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        await api.UpdateContactInfoAsync(
            SalonId,
            new UpdateSalonContactInfoRequest(PhoneNumber: null, WebsiteUrl: "https://example.com"));

        Assert.Equal(HttpMethod.Put, handler.LastMethod);
        Assert.Equal(
            string.Concat("/api/v1/salons/", SalonId.ToString(), "/contact-info"),
            handler.LastRequestUri!.AbsolutePath);

        var parsed = JsonSerializer.Deserialize<UpdateSalonContactInfoRequest>(
            handler.LastBody!,
            ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Null(parsed.PhoneNumber);
        Assert.Equal("https://example.com", parsed.WebsiteUrl);
    }

    [Fact]
    public async Task UpdateContactInfoAsync_ServerError_ThrowsWithStatusCode()
    {
        var handler = new StubHandler(
            HttpStatusCode.InternalServerError,
            """{"title":"Server error","status":500,"detail":"Unexpected failure."}""",
            "application/problem+json");
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.UpdateContactInfoAsync(
                SalonId,
                new UpdateSalonContactInfoRequest("+7 495 000-00-00", null)));

        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Equal("Unexpected failure.", exception.Message);
    }

    [Fact]
    public async Task GetBarbersAsync_Success_GetsSalonBarbersAndParsesList()
    {
        var handler = new StubHandler(HttpStatusCode.OK, BarbersJson());
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        var barbers = await api.GetBarbersAsync(SalonId);

        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal(
            string.Concat("/api/v1/salons/", SalonId.ToString(), "/barbers"),
            handler.LastRequestUri!.AbsolutePath);
        Assert.Equal(string.Empty, handler.LastRequestUri.Query);

        var barber = Assert.Single(barbers);
        Assert.Equal(BarberProfileId, barber.BarberProfileId);
        Assert.Equal(BarberUserId, barber.UserId);
        Assert.Equal("Тимур", barber.DisplayName);
        Assert.Equal("timur@example.com", barber.Email);
        Assert.True(barber.IsActive);
        Assert.True(barber.IsVerified);
    }

    [Fact]
    public async Task GetBarbersAsync_EmptyArray_ReturnsEmptyList()
    {
        var handler = new StubHandler(HttpStatusCode.OK, "[]");
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        var barbers = await api.GetBarbersAsync(SalonId);

        Assert.NotNull(barbers);
        Assert.Empty(barbers);
    }

    [Fact]
    public async Task GetBarbersAsync_NullBody_Throws()
    {
        var handler = new StubHandler(HttpStatusCode.OK, "null");
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        await Assert.ThrowsAsync<InvalidOperationException>(() => api.GetBarbersAsync(SalonId));
    }

    [Fact]
    public async Task GetBarbersAsync_Forbidden_ParsesAccessCode()
    {
        const string problemJson = """
            {
              "title": "Forbidden",
              "status": 403,
              "detail": "The salon is owned by another user.",
              "errorCodes": ["auth.forbidden"]
            }
            """;

        var handler = new StubHandler(
            HttpStatusCode.Forbidden,
            problemJson,
            "application/problem+json");
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.GetBarbersAsync(SalonId));

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.Contains("auth.forbidden", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task GetBarbersAsync_EmptySalonId_ThrowsWithoutRequest()
    {
        var handler = new StubHandler(HttpStatusCode.OK, "[]");
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        await Assert.ThrowsAsync<ArgumentException>(() => api.GetBarbersAsync(Guid.Empty));

        Assert.Null(handler.LastRequestUri);
    }

    [Fact]
    public async Task SearchBarberCandidatesAsync_SearchText_GetsEscapedQueryAndParsesCandidates()
    {
        const string search = "Иван & Ко";
        var handler = new StubHandler(HttpStatusCode.OK, BarbersJson());
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        var candidates = await api.SearchBarberCandidatesAsync(SalonId, search);

        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal(
            string.Concat("/api/v1/salons/", SalonId.ToString(), "/barber-candidates"),
            handler.LastRequestUri!.AbsolutePath);

        // Строка уходит экранированной: иначе пробел и «&» развалили бы query на параметры.
        var query = handler.LastRequestUri.Query;
        Assert.StartsWith("?search=", query, StringComparison.Ordinal);
        Assert.Contains("%26", query, StringComparison.Ordinal);
        Assert.Equal(search, Uri.UnescapeDataString(query["?search=".Length..]));

        var candidate = Assert.Single(candidates);
        Assert.Equal(BarberProfileId, candidate.BarberProfileId);
        Assert.Equal("Тимур", candidate.DisplayName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SearchBarberCandidatesAsync_BlankSearch_OmitsQueryParameter(string? search)
    {
        var handler = new StubHandler(HttpStatusCode.OK, "[]");
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        var candidates = await api.SearchBarberCandidatesAsync(SalonId, search);

        Assert.Equal(
            string.Concat("/api/v1/salons/", SalonId.ToString(), "/barber-candidates"),
            handler.LastRequestUri!.AbsolutePath);
        Assert.Equal(string.Empty, handler.LastRequestUri.Query);
        Assert.Empty(candidates);
    }

    [Fact]
    public async Task SearchBarberCandidatesAsync_TooShortSearch_ThrowsWithCode()
    {
        const string problemJson = """
            {
              "title": "Bad Request",
              "status": 400,
              "detail": "The search string must be at least 3 characters long.",
              "errorCodes": ["salon.barbers.search.tooShort"]
            }
            """;

        var handler = new StubHandler(
            HttpStatusCode.BadRequest,
            problemJson,
            "application/problem+json");
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.SearchBarberCandidatesAsync(SalonId, "ab"));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Contains("salon.barbers.search.tooShort", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Fact]
    public async Task AddBarberAsync_ValidProfile_PostsBarberToSalonPath()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        await api.AddBarberAsync(SalonId, BarberProfileId);

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal(
            string.Concat("/api/v1/salons/", SalonId.ToString(), "/barbers"),
            handler.LastRequestUri!.AbsolutePath);

        var parsed = JsonSerializer.Deserialize<AddSalonBarberRequest>(
            handler.LastBody!,
            ApiJson.Options);

        Assert.NotNull(parsed);
        Assert.Equal(BarberProfileId, parsed.BarberProfileId);
    }

    [Fact]
    public async Task AddBarberAsync_DuplicateBinding_ParsesCode()
    {
        const string problemJson = """
            {
              "title": "Conflict",
              "status": 409,
              "detail": "The barber is already attached to the salon.",
              "errorCodes": ["barberProfile.addSalon.duplicate"]
            }
            """;

        var handler = new StubHandler(
            HttpStatusCode.Conflict,
            problemJson,
            "application/problem+json");
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.AddBarberAsync(SalonId, BarberProfileId));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains(
            "barberProfile.addSalon.duplicate",
            exception.ErrorCodes,
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task AddBarberAsync_EmptyProfileId_ThrowsWithoutRequest()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        await Assert.ThrowsAsync<ArgumentException>(
            () => api.AddBarberAsync(SalonId, Guid.Empty));

        Assert.Null(handler.LastRequestUri);
    }

    [Fact]
    public async Task AddBarberByEmailAsync_ValidEmail_PostsEmailToByEmailPath()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        await api.AddBarberByEmailAsync(SalonId, "master@example.com");

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal(
            string.Concat("/api/v1/salons/", SalonId.ToString(), "/barbers/by-email"),
            handler.LastRequestUri!.AbsolutePath);

        using var body = JsonDocument.Parse(handler.LastBody!);

        Assert.Equal("master@example.com", body.RootElement.GetProperty("email").GetString());
    }

    [Fact]
    public async Task AddBarberByEmailAsync_NotBarber_ParsesCode()
    {
        const string problemJson = """
            {
              "title": "Conflict",
              "status": 409,
              "detail": "The user is not a barber.",
              "errorCodes": ["salon.barbers.notBarber"]
            }
            """;

        var handler = new StubHandler(
            HttpStatusCode.Conflict,
            problemJson,
            "application/problem+json");
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.AddBarberByEmailAsync(SalonId, "customer@example.com"));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("salon.barbers.notBarber", exception.ErrorCodes, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AddBarberByEmailAsync_BlankEmail_ThrowsWithoutRequest(string email)
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        await Assert.ThrowsAsync<ArgumentException>(
            () => api.AddBarberByEmailAsync(SalonId, email));

        Assert.Null(handler.LastRequestUri);
    }

    [Fact]
    public async Task RemoveBarberAsync_ValidProfile_DeletesBarberPath()
    {
        var handler = new StubHandler(HttpStatusCode.NoContent);
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        await api.RemoveBarberAsync(SalonId, BarberProfileId);

        Assert.Equal(HttpMethod.Delete, handler.LastMethod);
        Assert.Equal(
            string.Concat(
                "/api/v1/salons/",
                SalonId.ToString(),
                "/barbers/",
                BarberProfileId.ToString()),
            handler.LastRequestUri!.AbsolutePath);
        Assert.Null(handler.LastBody);
    }

    [Fact]
    public async Task RemoveBarberAsync_Owner_ThrowsWithOwnerCode()
    {
        const string problemJson = """
            {
              "title": "Conflict",
              "status": 409,
              "detail": "The salon owner cannot be removed from the salon.",
              "errorCodes": ["salon.barbers.owner"]
            }
            """;

        var handler = new StubHandler(
            HttpStatusCode.Conflict,
            problemJson,
            "application/problem+json");
        using var httpClient = CreateHttpClient(handler);
        var api = new SalonsApi(httpClient);

        var exception = await Assert.ThrowsAsync<BarberSearchApiException>(
            () => api.RemoveBarberAsync(SalonId, BarberProfileId));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("salon.barbers.owner", exception.ErrorCodes, StringComparer.Ordinal);
    }

    private static HttpClient CreateHttpClient(StubHandler handler) =>
        new(handler) { BaseAddress = new Uri("http://localhost:5243/") };

    private static UpdateSalonLocationRequest LocationRequest() => new(
        "Ленина, 1",
        "Москва",
        "Россия",
        "Europe/Moscow",
        55.7558,
        37.6173,
        "101000");

    private static string BarbersJson() => string.Concat("[", BarberJson(), "]");

    private static string BarberJson() => $$"""
        {
          "barberProfileId": "{{BarberProfileId:D}}",
          "userId": "{{BarberUserId:D}}",
          "displayName": "Тимур",
          "email": "timur@example.com",
          "isActive": true,
          "isVerified": true
        }
        """;

    private static CreateSalonRequest CreateRequest() => new(
        "Hairo",
        "Ленина, 1",
        "Москва",
        "Россия",
        "Europe/Moscow",
        55.7558,
        37.6173,
        PostalCode: null,
        PhoneNumber: null,
        WebsiteUrl: null,
        Kind: PlaceKind.Salon,
        IsListed: true,
        Type: SalonType.HairdressingSalon);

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
