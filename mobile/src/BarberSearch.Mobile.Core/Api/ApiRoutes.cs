namespace BarberSearch.Mobile.Core.Api;

/// <summary>
/// Единственное место, где задана версия API в пути.
/// </summary>
internal static class ApiRoutes
{
    /// <summary>Префикс всех клиентских запросов: <c>api/v1/</c>.</summary>
    public const string V1 = "api/v1/";

    /// <summary>Собирает путь запроса от <see cref="V1"/>.</summary>
    public static string Path(string relative) => V1 + relative;
}
