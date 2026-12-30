namespace BarberSearch.Mobile.Core.Navigation;

/// <summary>
/// Маршруты поддержки и признак того, что чат открыт из кабинета мастера.
/// </summary>
/// <remarks>
/// <para>
/// API и экраны поддержки не зависят от роли: мастер пользуется тем же чатом, историей и
/// обращением, что и клиент. Различается только точка возврата. Клиентская кнопка «Назад
/// к сообщениям» уводит в хаб вкладки «Сообщения», а мастеру нужен возврат в кабинет,
/// поэтому источник передаётся строкой запроса <c>source=cabinet</c> через чат, историю и
/// обращение.
/// </para>
/// <para>
/// Строки собираются здесь, а не в страницах, чтобы передача источника и точка возврата
/// были одной проверяемой единицей: страница только читает <see cref="IsCabinetSource"/>.
/// Без источника маршруты остаются прежними, поэтому клиентский путь не меняется.
/// </para>
/// </remarks>
public static class SupportRoutes
{
    /// <summary>
    /// Маршрут страницы «Поддержка».
    /// </summary>
    public const string Support = "support";

    /// <summary>
    /// Маршрут истории закрытых обращений.
    /// </summary>
    public const string History = "support-history";

    /// <summary>
    /// Маршрут переписки закрытого обращения.
    /// </summary>
    public const string Request = "support-request";

    /// <summary>
    /// Имя параметра строки запроса с источником открытия.
    /// </summary>
    public const string SourceParameter = "source";

    /// <summary>
    /// Значение <see cref="SourceParameter"/> для входа из кабинета мастера.
    /// </summary>
    public const string CabinetSource = "cabinet";

    /// <summary>
    /// Хаб вкладки «Сообщения», куда возвращает клиентская кнопка обращения.
    /// </summary>
    public const string MessagesHub = "//messages";

    /// <summary>
    /// Адрес страницы поддержки.
    /// </summary>
    /// <param name="fromCabinet">
    /// <c>true</c> — вход из кабинета мастера: к адресу добавляется источник.
    /// </param>
    /// <returns>Относительный маршрут Shell.</returns>
    public static string SupportUri(bool fromCabinet) =>
        WithSource(Support, fromCabinet);

    /// <summary>
    /// Адрес истории обращений.
    /// </summary>
    /// <param name="fromCabinet">
    /// <c>true</c> — история открыта из чата мастера: источник едет дальше.
    /// </param>
    /// <returns>Относительный маршрут Shell.</returns>
    public static string HistoryUri(bool fromCabinet) =>
        WithSource(History, fromCabinet);

    /// <summary>
    /// Адрес переписки закрытого обращения.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="fromCabinet">
    /// <c>true</c> — обращение открыто из истории мастера: источник едет дальше.
    /// </param>
    /// <returns>Относительный маршрут Shell с идентификатором.</returns>
    public static string RequestUri(Guid requestId, bool fromCabinet)
    {
        var uri = string.Concat(Request, "?id=", requestId.ToString("D"));

        return fromCabinet
            ? string.Concat(uri, "&", SourceParameter, "=", CabinetSource)
            : uri;
    }

    /// <summary>
    /// Куда возвращает кнопка переписки закрытого обращения.
    /// </summary>
    /// <param name="fromCabinet">
    /// <c>true</c> — вернуться на шаг назад, в историю мастера; <c>false</c> — в хаб
    /// «Сообщений», как у клиента.
    /// </param>
    /// <returns>Маршрут для <c>GoToAsync</c>.</returns>
    public static string RequestBackRoute(bool fromCabinet) =>
        fromCabinet ? ".." : MessagesHub;

    /// <summary>
    /// Открыт ли чат из кабинета мастера.
    /// </summary>
    /// <param name="query">Параметры маршрута; <c>null</c> — параметров нет.</param>
    /// <returns><c>true</c>, если источник — кабинет мастера.</returns>
    public static bool IsCabinetSource(IDictionary<string, object>? query) =>
        query is not null
        && query.TryGetValue(SourceParameter, out var value)
        && IsCabinetSource(value?.ToString());

    /// <summary>
    /// Совпадает ли значение источника с кабинетом мастера.
    /// </summary>
    /// <param name="source">Значение параметра <see cref="SourceParameter"/>.</param>
    /// <returns><c>true</c>, если это <see cref="CabinetSource"/>.</returns>
    public static bool IsCabinetSource(string? source) =>
        string.Equals(source, CabinetSource, StringComparison.Ordinal);

    /// <summary>
    /// Добавляет источник к относительному маршруту.
    /// </summary>
    /// <param name="route">Маршрут без строки запроса.</param>
    /// <param name="fromCabinet">Добавлять ли источник.</param>
    /// <returns>Маршрут с источником либо прежний маршрут.</returns>
    private static string WithSource(string route, bool fromCabinet) =>
        fromCabinet
            ? string.Concat(route, "?", SourceParameter, "=", CabinetSource)
            : route;
}
