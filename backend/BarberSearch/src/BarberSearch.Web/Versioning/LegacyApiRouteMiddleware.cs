using System.Globalization;

namespace BarberSearch.Web.Versioning;

/// <summary>
/// Мост между клиентами, вызывающими пути без версии, и версионированными маршрутами.
/// </summary>
/// <remarks>
/// Версионирование вводится на живом API: в сторах уже установлены сборки мобильного клиента,
/// которые вызывают <c>/api/bookings</c> и не могут быть обновлены одновременно с сервером.
/// Поэтому путь без сегмента версии не отвергается, а переписывается на путь текущей версии
/// (<c>/api/v1/bookings</c>) — маршрут остаётся один, без дублирующих шаблонов на каждом
/// контроллере и без расхождений в OpenAPI.
/// <para>
/// Ответ на переписанный путь помечается <c>Deprecation: true</c> (RFC 9745): клиент и прокси
/// видят, что форма вызова устарела, хотя данные отдаёт та же версия.
/// </para>
/// <para>
/// Middleware ставится после журнала запросов намеренно: в лог попадает URL, который клиент
/// вызвал на самом деле. Так объём легаси-трафика считается по журналу (пути <c>/api/</c> без
/// <c>/v1/</c>), и решение «выключаем легаси-пути» принимается по цифрам, а не по интуиции.
/// </para>
/// </remarks>
public sealed class LegacyApiRouteMiddleware
{
    private readonly RequestDelegate _next;

    /// <summary>
    /// Создаёт middleware.
    /// </summary>
    /// <param name="next">Следующий обработчик конвейера.</param>
    public LegacyApiRouteMiddleware(RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);
        _next = next;
    }

    /// <summary>
    /// Переписывает путь без сегмента версии и передаёт запрос дальше.
    /// </summary>
    /// <param name="context">Контекст запроса.</param>
    /// <returns>Задача обработки запроса.</returns>
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (LegacyApiRoute.TryGetVersionedPath(context.Request.Path, out var versionedPath))
        {
            context.Request.Path = versionedPath;
            context.Response.Headers[LegacyApiRoute.DEPRECATION_HEADER] = "true";
        }

        return _next(context);
    }
}

/// <summary>
/// Правило переписывания легаси-пути в путь с версией и список исключений из версионирования.
/// </summary>
/// <remarks>
/// Вынесено из middleware отдельным типом без зависимостей, чтобы правило проверялось тестом
/// на строках, а не только через запущенный хост.
/// </remarks>
public static class LegacyApiRoute
{
    /// <summary>
    /// Заголовок ответа, помечающий вызов устаревшей формы URL (RFC 9745).
    /// </summary>
    public const string DEPRECATION_HEADER = "Deprecation";

    /// <summary>
    /// Префикс версионируемого пространства путей.
    /// </summary>
    public const string API_PREFIX = "/api/";

    /// <summary>
    /// Первые сегменты под <c>/api/</c>, которые версионированию не подлежат.
    /// </summary>
    /// <remarks>
    /// <c>media</c> — URL кадров хранятся в базе (<c>portfolio_photos.url</c>,
    /// <c>users.avatar_url</c>) и являются идентификатором контента, а не частью контракта API:
    /// сегмент версии в них означал бы миграцию данных и инвалидацию всех сохранённых ссылок.
    /// <c>telegram</c> — адрес вебхука зарегистрирован в Telegram Bot API, внешняя система
    /// вызывает его по фиксированному URL и «переехать» на новую версию не может.
    /// </remarks>
    public static IReadOnlySet<string> VersionNeutralPrefixes { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "media",
            "telegram"
        };

    private static readonly string CurrentVersionSegment =
        ApiVersions.Default.ToString(
            ApiVersioningExtensions.GROUP_NAME_FORMAT,
            CultureInfo.InvariantCulture);

    /// <summary>
    /// Возвращает путь с сегментом текущей версии, если исходный путь версионируемый и версии в нём нет.
    /// </summary>
    /// <param name="path">Путь входящего запроса.</param>
    /// <param name="versionedPath">Путь с подставленным сегментом версии.</param>
    /// <returns><c>true</c>, если путь нужно переписать.</returns>
    public static bool TryGetVersionedPath(PathString path, out PathString versionedPath)
    {
        versionedPath = default;

        if (!TryGetFirstSegment(path, out var head)
            || IsVersionSegment(head)
            || VersionNeutralPrefixes.Contains(head))
        {
            return false;
        }

        versionedPath = new PathString(
            $"{API_PREFIX}{CurrentVersionSegment}/{path.Value![API_PREFIX.Length..]}");

        return true;
    }

    /// <summary>
    /// Возвращает сегмент версии из пути (<c>v1</c> у <c>/api/v1/bookings</c>), если он там есть.
    /// </summary>
    /// <param name="path">Путь входящего запроса.</param>
    /// <param name="segment">Найденный сегмент версии.</param>
    /// <returns><c>true</c>, если путь начинается с <c>/api/v{version}/</c>.</returns>
    public static bool TryGetVersionSegment(PathString path, out string segment)
    {
        segment = string.Empty;

        if (!TryGetFirstSegment(path, out var head) || !IsVersionSegment(head))
        {
            return false;
        }

        segment = head;

        return true;
    }

    /// <summary>
    /// Разбирает первый сегмент после <c>/api/</c>.
    /// </summary>
    /// <param name="path">Путь входящего запроса.</param>
    /// <param name="segment">Первый сегмент после <c>/api/</c>.</param>
    /// <returns><c>false</c>, если путь не лежит в <c>/api/</c> или сегментов после него нет.</returns>
    private static bool TryGetFirstSegment(PathString path, out string segment)
    {
        segment = string.Empty;

        var value = path.Value;

        if (string.IsNullOrEmpty(value)
            || !value.StartsWith(API_PREFIX, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rest = value[API_PREFIX.Length..];

        if (rest.Length == 0)
        {
            return false;
        }

        var separator = rest.IndexOf('/');
        segment = separator < 0 ? rest : rest[..separator];

        return true;
    }

    /// <summary>
    /// Проверяет, что сегмент уже содержит версию (<c>v1</c>, <c>v2.0</c>): такие пути не трогаем —
    /// неизвестная версия должна получить <c>400</c> от политики версионирования, а не молча
    /// уехать в текущую.
    /// </summary>
    /// <param name="segment">Первый сегмент после <c>/api/</c>.</param>
    /// <returns><c>true</c>, если сегмент похож на версию.</returns>
    /// <remarks>
    /// Разбор руками, а не <see cref="Version.TryParse(string, out Version)"/>: тот не принимает
    /// мажор без минора (<c>"1"</c>), а именно эта форма и стоит в URL — <c>/api/v1/…</c>.
    /// </remarks>
    private static bool IsVersionSegment(string segment)
    {
        if (segment.Length < 2 || (segment[0] != 'v' && segment[0] != 'V'))
        {
            return false;
        }

        var digits = 0;
        var dots = 0;

        for (var index = 1; index < segment.Length; index++)
        {
            var symbol = segment[index];

            if (char.IsAsciiDigit(symbol))
            {
                digits++;
                continue;
            }

            if (symbol == '.')
            {
                dots++;
                continue;
            }

            return false;
        }

        return digits > 0
            && dots <= 1
            && segment[1] != '.'
            && segment[^1] != '.';
    }
}

/// <summary>
/// Регистрация <see cref="LegacyApiRouteMiddleware"/> в конвейере.
/// </summary>
public static class LegacyApiRouteExtensions
{
    /// <summary>
    /// Включает поддержку путей без сегмента версии.
    /// </summary>
    /// <param name="app">Приложение.</param>
    /// <returns>То же приложение — для цепочки.</returns>
    public static IApplicationBuilder UseLegacyApiRouteCompatibility(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.UseMiddleware<LegacyApiRouteMiddleware>();
    }
}
