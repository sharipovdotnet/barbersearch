using Asp.Versioning.ApiExplorer;
using Microsoft.AspNetCore.Mvc;

namespace BarberSearch.Web.Versioning;

/// <summary>
/// Отвергает запрос с версией, которой сервер не реализует, до маршрутизации и до авторизации.
/// </summary>
/// <remarks>
/// Библиотека версионирования сама отвечает <c>400</c> только тогда, когда маршрутизация нашла
/// кандидатов и не смогла выбрать версию. В этом приложении fallback-политика авторизации
/// закрывает всё, что не сопоставилось с endpoint'ом, поэтому <c>/api/v2/…</c> без явной проверки
/// получало бы <c>401</c> — тот же ответ, что и на несуществующий путь. Клиент, перепутавший
/// версию, должен видеть причину, а не «нужна авторизация».
/// <para>
/// Проверка идёт по сегменту URL и списку объявленных версий, то есть не зависит от
/// аутентификации и от наличия конкретного эндпоинта: <c>/api/v2/nothing-here</c> тоже <c>400</c>.
/// </para>
/// </remarks>
public sealed class UnsupportedApiVersionMiddleware
{
    /// <summary>
    /// Заголовок со списком версий, которые сервер обслуживает.
    /// </summary>
    public const string SUPPORTED_VERSIONS_HEADER = "api-supported-versions";

    /// <summary>
    /// Код ошибки в расширении <c>errorCodes</c>: клиент отличает неподдерживаемую версию
    /// от прочих <c>400</c>, не разбирая текст.
    /// </summary>
    public const string UNSUPPORTED_VERSION_CODE = "api.version.unsupported";

    private readonly RequestDelegate _next;
    private readonly HashSet<string> _supported;
    private readonly string _supportedList;

    /// <summary>
    /// Создаёт middleware по списку объявленных версий.
    /// </summary>
    /// <param name="next">Следующий обработчик конвейера.</param>
    /// <param name="descriptions">Описания версий из ApiExplorer — единственный источник списка.</param>
    public UnsupportedApiVersionMiddleware(
        RequestDelegate next,
        IApiVersionDescriptionProvider descriptions)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(descriptions);

        _next = next;

        var groupNames = descriptions.ApiVersionDescriptions
            .Select(description => description.GroupName)
            .ToArray();

        // В заголовке — та же форма, что у ReportApiVersions библиотеки ("1.0"), а не имя группы
        // ("v1"): один заголовок не должен приходить в двух форматах в зависимости от ответа.
        var versions = descriptions.ApiVersionDescriptions
            .Select(description => description.ApiVersion.ToString())
            .ToArray();

        _supported = groupNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _supportedList = string.Join(", ", versions);
    }

    /// <summary>
    /// Проверяет сегмент версии и либо отвечает <c>400</c>, либо передаёт запрос дальше.
    /// </summary>
    /// <param name="context">Контекст запроса.</param>
    /// <returns>Задача обработки запроса.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!LegacyApiRoute.TryGetVersionSegment(context.Request.Path, out var segment)
            || _supported.Contains(segment))
        {
            await _next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        context.Response.Headers[SUPPORTED_VERSIONS_HEADER] = _supportedList;

        var problemDetails = new ProblemDetails
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "The requested API version is not supported.",
            Detail = $"Supported API versions: {_supportedList}."
        };

        problemDetails.Extensions["errorCodes"] = new[] { UNSUPPORTED_VERSION_CODE };

        await context.RequestServices
            .GetRequiredService<IProblemDetailsService>()
            .WriteAsync(new ProblemDetailsContext
            {
                HttpContext = context,
                ProblemDetails = problemDetails
            });
    }
}

/// <summary>
/// Регистрация <see cref="UnsupportedApiVersionMiddleware"/> в конвейере.
/// </summary>
public static class UnsupportedApiVersionExtensions
{
    /// <summary>
    /// Включает проверку версии из URL до маршрутизации.
    /// </summary>
    /// <param name="app">Приложение.</param>
    /// <returns>То же приложение — для цепочки.</returns>
    public static IApplicationBuilder UseUnsupportedApiVersionGuard(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.UseMiddleware<UnsupportedApiVersionMiddleware>();
    }
}
