using Asp.Versioning;

namespace BarberSearch.Web.Versioning;

/// <summary>
/// Версии контракта HTTP API, которые сервер обязан поддерживать одновременно.
/// </summary>
/// <remarks>
/// Строка, а не <see cref="Asp.Versioning.ApiVersion"/>: атрибут <c>[ApiVersion]</c> требует
/// compile-time константу, поэтому единственный источник правды для контроллеров — <see cref="V1"/>.
/// Разбор в <see cref="ApiVersion"/> делает сама библиотека версионирования.
/// <para>
/// Добавление <c>V2</c> — это не «переименовать V1»: новая константа плюс новые контроллеры
/// (или новые действия) под ней, а V1 продолжает работать до конца окна деприкации.
/// Порядок описан в AGENT.md, раздел «Версионирование API».
/// </para>
/// </remarks>
public static class ApiVersions
{
    /// <summary>
    /// Первая версия контракта: все эндпоинты, существовавшие до введения версионирования.
    /// </summary>
    public const string V1 = "1.0";

    /// <summary>
    /// Версия, которую получает клиент, не указавший версию явно (легаси-путь без сегмента версии).
    /// </summary>
    public const string Current = V1;

    /// <summary>
    /// Та же версия, что <see cref="Current"/>, в разобранном виде — для настроек библиотеки.
    /// </summary>
    /// <remarks>
    /// Отдельное значение, а не разбор строки: <see cref="Asp.Versioning.ApiVersion"/> не имеет
    /// статического <c>Parse</c>, а согласованность пары проверяет интеграционный тест
    /// (<c>ApiVersioningTests</c>): описание версии из ApiExplorer должно давать строку
    /// <see cref="Current"/> и группу <c>v1</c>.
    /// </remarks>
    public static ApiVersion Default { get; } = new(1, 0);
}
