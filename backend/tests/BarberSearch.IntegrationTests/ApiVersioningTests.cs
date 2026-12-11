using System.Net;
using System.Text.Json;
using Asp.Versioning.ApiExplorer;
using BarberSearch.Domain.HairServices;
using BarberSearch.Web.Versioning;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Версионирование HTTP API: переписывание легаси-путей, заголовки деприкации и защита
/// от случайно добавленного неверсионированного контроллера.
/// </summary>
/// <remarks>
/// Правило <see cref="LegacyApiRoute.TryGetVersionedPath"/> — чистая функция над строкой,
/// поэтому его таблица путей проверяется без хоста и базы. Остальные сценарии идут через
/// настоящий конвейер: важно, что middleware стоит в нужном месте, а заголовки
/// <c>Deprecation</c> и <c>api-supported-versions</c> доходят до клиента.
/// <para>
/// Версия в пути — единственный способ её передачи, поэтому запрос без сегмента версии
/// не «молча получает текущую», а переписывается middleware на <c>/api/v1/…</c>
/// и помечается устаревшим.
/// </para>
/// </remarks>
[Collection(IntegrationCollection.Name)]
public sealed class ApiVersioningTests
{
    private readonly PostgresFixture _database;

    public ApiVersioningTests(PostgresFixture database)
    {
        _database = database;
    }

    /// <summary>
    /// Легаси-путь без сегмента версии переписывается на путь текущей версии, а хвост
    /// маршрута (включая GUID'ы) остаётся нетронутым.
    /// </summary>
    [Theory]
    [InlineData("/api/specializations", "/api/v1/specializations")]
    [InlineData("/api/admin/users", "/api/v1/admin/users")]
    [InlineData(
        "/api/barber-profiles/11111111-1111-1111-1111-111111111111/salons/22222222-2222-2222-2222-222222222222",
        "/api/v1/barber-profiles/11111111-1111-1111-1111-111111111111/salons/22222222-2222-2222-2222-222222222222")]
    public void Legacy_path_is_rewritten_to_the_current_version(string path, string expected)
    {
        Assert.True(LegacyApiRoute.TryGetVersionedPath(path, out var versionedPath));

        Assert.Equal(expected, versionedPath.Value);
    }

    /// <summary>
    /// Пути с версией, версионно-нейтральные префиксы и всё, что не является <c>/api/</c>,
    /// middleware не трогает: неизвестная версия должна дойти до политики версионирования.
    /// </summary>
    [Theory]
    [InlineData("/api/v1/specializations")]
    [InlineData("/api/v2/specializations")]
    [InlineData("/api/media/avatars/x/y.webp")]
    [InlineData("/api/telegram/webhook")]
    [InlineData("/health/live")]
    [InlineData("/")]
    [InlineData("/api")]
    [InlineData("/api/")]
    public void Path_with_version_or_outside_api_is_not_rewritten(string path)
    {
        Assert.False(LegacyApiRoute.TryGetVersionedPath(path, out var versionedPath));
        Assert.False(versionedPath.HasValue);
    }

    /// <summary>
    /// Префикс <c>/api/</c> сравнивается без учёта регистра, но в результат подставляется
    /// канонический префикс: клиент с <c>/API/</c> получает тот же маршрут.
    /// </summary>
    [Fact]
    public void Version_prefix_match_is_case_insensitive()
    {
        Assert.True(LegacyApiRoute.TryGetVersionedPath("/API/specializations", out var versionedPath));

        Assert.Equal("/api/v1/specializations", versionedPath.Value);
    }

    /// <summary>
    /// Легаси-путь отдаёт тот же JSON, что и версионированный, но помечен
    /// <c>Deprecation: true</c>; у версионированного запроса этого заголовка нет.
    /// </summary>
    [Fact(Timeout = 180_000)]
    public async Task Legacy_path_returns_the_versioned_payload_and_is_marked_deprecated()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);

        await data.CreateSpecializationAsync("Alpha Specialization");
        await data.CreateSpecializationAsync(
            "Zeta Specialization",
            category: ServiceCategory.Beard);

        using var legacy = await app.Client.GetAsync("api/specializations");
        using var versioned = await app.Client.GetAsync("api/v1/specializations");

        Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);
        Assert.Equal(HttpStatusCode.OK, versioned.StatusCode);

        using var legacyJson = JsonDocument.Parse(await legacy.Content.ReadAsStringAsync());
        using var versionedJson = JsonDocument.Parse(await versioned.Content.ReadAsStringAsync());

        // Один и тот же обработчик и сериализатор — тело обязано совпасть побайтно.
        Assert.Equal(2, legacyJson.RootElement.GetArrayLength());
        Assert.Equal(
            versionedJson.RootElement.GetRawText(),
            legacyJson.RootElement.GetRawText());

        Assert.Equal(
            "true",
            Assert.Single(legacy.Headers.GetValues(LegacyApiRoute.DEPRECATION_HEADER)));
        Assert.False(versioned.Headers.Contains(LegacyApiRoute.DEPRECATION_HEADER));
    }

    /// <summary>
    /// Ответ версионированного эндпоинта объявляет поддерживаемые версии:
    /// <c>api-supported-versions</c> содержит <c>1.0</c>.
    /// </summary>
    [Fact(Timeout = 180_000)]
    public async Task Versioned_response_advertises_the_supported_api_version()
    {
        await using var app = await TestApp.StartAsync(_database);

        using var response = await app.Client.GetAsync("api/v1/specializations");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(
            response.Headers.TryGetValues("api-supported-versions", out var values),
            "Ответ версионированного эндпоинта обязан содержать api-supported-versions");
        Assert.Contains(
            ApiVersions.V1,
            values!.SelectMany(value => value.Split(',')).Select(value => value.Trim()));
    }

    /// <summary>
    /// Неизвестная версия в URL отвергается с <c>400</c>, а не тихо обслуживается текущей.
    /// </summary>
    /// <remarks>
    /// Проверка стоит до авторизации (см. <c>UnsupportedApiVersionMiddleware</c>): иначе
    /// fallback-политика ответила бы <c>401</c> — как на любой неизвестный путь, — и клиент
    /// не отличил бы опечатку в версии от отсутствия токена.
    /// </remarks>
    [Fact(Timeout = 180_000)]
    public async Task Unknown_version_is_rejected_with_bad_request()
    {
        await using var app = await TestApp.StartAsync(_database);

        using var response = await app.Client.GetAsync("api/v2/specializations");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        // Ответ говорит, какие версии сервер всё-таки обслуживает.
        Assert.True(response.Headers.TryGetValues("api-supported-versions", out var versions));
        Assert.Equal(ApiVersions.V1, Assert.Single(versions!));

        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("api.version.unsupported", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>api/media/…</c> остаётся вне версионирования: старый путь отвечает как обычно
    /// и не помечается устаревшим, а формы с сегментом версии не существует вовсе.
    /// </summary>
    [Fact(Timeout = 180_000)]
    public async Task Media_urls_stay_version_neutral()
    {
        await using var app = await TestApp.StartAsync(_database);

        var neutralUrl = $"api/media/avatars/{Guid.NewGuid()}/{Guid.NewGuid():N}.webp";
        var versionedUrl = $"api/v1/media/avatars/{Guid.NewGuid()}/{Guid.NewGuid():N}.webp";

        using var neutral = await app.Client.GetAsync(neutralUrl);
        using var versioned = await app.Client.GetAsync(versionedUrl);

        // Файлов нет, поэтому нейтральный путь отвечает 404 из самого контроллера.
        Assert.Equal(HttpStatusCode.NotFound, neutral.StatusCode);

        // Версионированной формы media-URL не существует: путь не сопоставляется ни с одним
        // endpoint'ом, и fallback-политика отвечает так же, как на любой неизвестный путь.
        Assert.Equal(HttpStatusCode.Unauthorized, versioned.StatusCode);

        Assert.False(
            neutral.Headers.Contains(LegacyApiRoute.DEPRECATION_HEADER),
            "Версионно-нейтральный media-путь не должен помечаться Deprecation");
    }

    /// <summary>
    /// Ни один контроллер не добавлен с неверсионированным маршрутом: исключения — только
    /// явно нейтральные <c>api/media/…</c> и <c>api/telegram/…</c>.
    /// </summary>
    /// <remarks>
    /// Проверяются реальные endpoint'ы хоста, а не исходники: так тест поймает контроллер,
    /// добавленный в обход соглашения, и не разойдётся с тем, что действительно
    /// маршрутизируется.
    /// </remarks>
    [Fact(Timeout = 180_000)]
    public async Task Every_controller_route_is_versioned_or_explicitly_neutral()
    {
        await using var app = await TestApp.StartAsync(_database);

        var templates = app.Services
            .GetRequiredService<EndpointDataSource>()
            .Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is not null)
            .Select(endpoint => endpoint.RoutePattern.RawText ?? string.Empty)
            .ToList();

        Assert.NotEmpty(templates);

        var unversioned = templates
            .Where(template => !template.Contains("v{version:apiVersion}", StringComparison.Ordinal)
                && !template.StartsWith("api/media/", StringComparison.Ordinal)
                && !template.StartsWith("api/telegram/", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(
            unversioned.Count == 0,
            $"Контроллерные маршруты без версии: {string.Join(", ", unversioned)}");
    }

    /// <summary>
    /// ApiExplorer видит ровно одну версию — <c>v1</c>/<c>1.0</c> — и она не помечена
    /// устаревшей: по этому списку строятся документы OpenAPI <c>/openapi/v1.json</c>.
    /// </summary>
    [Fact(Timeout = 180_000)]
    public async Task Api_explorer_reports_exactly_one_version()
    {
        await using var app = await TestApp.StartAsync(_database);

        var provider = app.Services.GetRequiredService<IApiVersionDescriptionProvider>();
        var description = Assert.Single(provider.ApiVersionDescriptions);

        Assert.Equal("v1", description.GroupName);
        Assert.Equal(ApiVersions.V1, description.ApiVersion.ToString());
        Assert.False(description.IsDeprecated);
    }
}
