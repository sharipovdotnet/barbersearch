using System.Globalization;
using BarberSearch.Mobile.Core.Location;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки ссылок 2ГИС для кнопки «На карте»: порядок «долгота,широта», инвариантная запись
/// дробной части и экранирование адреса в запасном поиске.
/// </summary>
/// <remarks>
/// Русская локаль пишет дробную часть через запятую, и пара координат превратилась бы в четыре
/// числа: тест с подменённой культурой ловит такую регрессию, не открывая карту.
/// </remarks>
public sealed class TwoGisRouteTests
{
    [Fact]
    public void BuildDeepLink_Destination_BuildsRouteInApp()
    {
        var uri = TwoGisRoute.BuildDeepLink(new GeoPosition(55.755826, 37.6173));

        Assert.Equal("dgis://2gis.ru/routeSearch/rsType/car/to/37.6173,55.755826", uri.AbsoluteUri);
    }

    [Fact]
    public void BuildWeb_Destination_BuildsSameRouteOnSite()
    {
        var uri = TwoGisRoute.BuildWeb(new GeoPosition(55.755826, 37.6173));

        Assert.Equal("https://2gis.ru/routeSearch/rsType/car/to/37.6173,55.755826", uri.AbsoluteUri);
    }

    [Fact]
    public void BuildDeepLink_RussianCulture_KeepsInvariantDecimalSeparator()
    {
        var previous = CultureInfo.CurrentCulture;

        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");

            var uri = TwoGisRoute.BuildDeepLink(new GeoPosition(55.755826, 37.6173));

            Assert.Equal("dgis://2gis.ru/routeSearch/rsType/car/to/37.6173,55.755826", uri.AbsoluteUri);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void BuildSearch_Address_EscapesCityAndStreet()
    {
        var uri = TwoGisRoute.BuildSearch("  Москва, ул. Тверская, 1  ");

        Assert.Equal(
            string.Concat("https://2gis.ru/search/", Uri.EscapeDataString("Москва, ул. Тверская, 1")),
            uri.AbsoluteUri);
    }
}
