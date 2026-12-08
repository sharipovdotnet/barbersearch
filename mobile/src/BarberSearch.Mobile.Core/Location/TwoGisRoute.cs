using System.Globalization;

namespace BarberSearch.Mobile.Core.Location;

/// <summary>
/// Ссылки 2ГИС: маршрут до салона и запасной поиск по адресу.
/// </summary>
/// <remarks>
/// <para>
/// 2ГИС принимает точку в порядке «долгота,широта» без пробела и с точкой в дробной части,
/// поэтому координаты форматируются инвариантной культурой: русская локаль записала бы их
/// через запятую и превратила пару в четыре числа. Адрес маршрута не содержит: начало 2ГИС
/// берёт из геопозиции телефона сам, а точка салона уже переведена из адреса геокодером.
/// </para>
/// <para>
/// <c>dgis:</c> — схема приложения; веб-ссылка нужна, когда 2ГИС не установлен. Поиск по
/// адресу — последний запасной вариант экрана, когда геокодер не дал точки: салон всё равно
/// виден на карте, а маршрут человек достраивает в приложении.
/// </para>
/// </remarks>
public static class TwoGisRoute
{
    private const string RoutePath = "routeSearch/rsType/car";
    private const string SearchPath = "search";

    /// <summary>
    /// Ссылка приложения 2ГИС с построенным автомобильным маршрутом до точки.
    /// </summary>
    /// <param name="destination">Точка салона.</param>
    public static Uri BuildDeepLink(GeoPosition destination) =>
        new(string.Concat("dgis://2gis.ru/", RoutePath, "/to/", Point(destination)));

    /// <summary>
    /// Веб-ссылка с тем же маршрутом: её понимают браузер и приложение 2ГИС.
    /// </summary>
    /// <param name="destination">Точка салона.</param>
    public static Uri BuildWeb(GeoPosition destination) =>
        new(string.Concat("https://2gis.ru/", RoutePath, "/to/", Point(destination)));

    /// <summary>
    /// Поиск 2ГИС по адресу — запасная ссылка, когда координаты получить не удалось.
    /// </summary>
    /// <param name="address">Город и адрес салона.</param>
    public static Uri BuildSearch(string address) =>
        new(string.Concat("https://2gis.ru/", SearchPath, "/", Uri.EscapeDataString(address.Trim())));

    /// <summary>
    /// Пара «долгота,широта» в формате, который принимает 2ГИС.
    /// </summary>
    private static string Point(GeoPosition position) => string.Concat(
        position.Longitude.ToString("0.######", CultureInfo.InvariantCulture),
        ",",
        position.Latitude.ToString("0.######", CultureInfo.InvariantCulture));
}
