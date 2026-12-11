using Asp.Versioning;
using Asp.Versioning.ApiExplorer;
using Asp.Versioning.OpenApi;
using BarberSearch.Web.OpenApi;

namespace BarberSearch.Web.Versioning;

/// <summary>
/// Регистрация версионирования HTTP API: единственное место, где выбирается способ передачи версии.
/// </summary>
/// <remarks>
/// Версия — сегмент URL (<c>/api/v1/bookings</c>), а не заголовок и не media type. Для мобильного
/// клиента это единственный способ, при котором версия видна в логах, в кэше на прокси и в
/// <c>curl</c> без дополнительных заголовков; <c>Vary</c> и настройка CDN при этом не нужны.
/// <para>
/// <see cref="ApiVersioningOptions.AssumeDefaultVersionWhenUnspecified"/> выключен намеренно:
/// запрос без версии не должен молча получить «текущую» — иначе следующая версия незаметно
/// поменяет ответ старому клиенту. Легаси-пути без сегмента обслуживает
/// <see cref="LegacyApiRouteMiddleware"/>, который подставляет версию явно и помечает ответ
/// заголовком <c>Deprecation</c>.
/// </para>
/// </remarks>
public static class ApiVersioningExtensions
{
    /// <summary>
    /// Имя route constraint для сегмента версии; используется в шаблонах контроллеров.
    /// </summary>
    public const string ROUTE_CONSTRAINT = "apiVersion";

    /// <summary>
    /// Формат группы OpenAPI и сегмента URL: <c>v</c> плюс мажорная версия — <c>v1</c>.
    /// </summary>
    /// <remarks>
    /// Минор в URL не выносится: <c>v1.0</c> и <c>v1</c> — одна и та же версия, и вторая форма
    /// только плодит несовместимые ссылки. Поэтому и constraint, и документы OpenAPI, и
    /// подстановка в пути используют один формат.
    /// </remarks>
    public const string GROUP_NAME_FORMAT = "'v'VVV";

    /// <summary>
    /// Подключает политику версионирования и её интеграцию с MVC, ApiExplorer и OpenAPI.
    /// </summary>
    /// <remarks>
    /// <see cref="ApiVersioningOptions.ReportApiVersions"/> добавляет в каждый версионируемый
    /// ответ <c>api-supported-versions</c> (и <c>api-deprecated-versions</c>, когда версия
    /// объявлена устаревшей): клиент узнаёт, что ещё живёт, не заглядывая в документацию.
    /// <para>
    /// Документов OpenAPI столько же, сколько версий: <c>AddOpenApi</c> библиотеки заменяет
    /// одиночный документ ASP.NET Core, и <c>/openapi/v1.json</c> описывает ровно v1.
    /// </para>
    /// </remarks>
    /// <param name="services">Коллекция сервисов приложения.</param>
    /// <returns>Та же коллекция — для цепочки регистраций.</returns>
    public static IServiceCollection AddAppApiVersioning(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var builder = services.AddApiVersioning(options =>
        {
            options.DefaultApiVersion = ApiVersions.Default;
            options.AssumeDefaultVersionWhenUnspecified = false;
            options.ApiVersionReader = new UrlSegmentApiVersionReader();
            options.ReportApiVersions = true;
            options.RouteConstraintName = ROUTE_CONSTRAINT;
        });

        // AddMvc — не «добавить MVC» (контроллеры уже зарегистрированы), а подключить
        // конвенции и фильтры версионирования к конвейеру MVC.
        builder.AddMvc();

        builder.AddApiExplorer(options =>
        {
            options.GroupNameFormat = GROUP_NAME_FORMAT;

            // {version:apiVersion} в шаблонах маршрутов заменяется на v1 в документе OpenAPI:
            // клиент видит ровно тот URL, который должен вызывать.
            options.SubstituteApiVersionInUrl = true;
        });

        builder.AddOpenApi(options =>
        {
            // Схема bearer-авторизации одинакова для всех версий: трансформатор один.
            options.Document.AddDocumentTransformer<BearerSecuritySchemeTransformer>();
        });

        return services;
    }
}
