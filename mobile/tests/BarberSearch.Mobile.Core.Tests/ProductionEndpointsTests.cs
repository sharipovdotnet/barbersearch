using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Configuration;
using BarberSearch.Mobile.Core.Legal;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки адреса production-стенда: TLS, порт по умолчанию и склейка путей.
/// </summary>
/// <remarks>
/// Адрес стенда — константа, но ошибка в ней не видна ни компилятору, ни тестам ViewModel:
/// приложение просто перестаёт ходить в сеть. Три вещи проверяются здесь потому, что каждая
/// ломает клиента по-своему: <c>http</c> блокирует iOS (ATS) и помечает сборку в Play;
/// лишний порт или путь съедает относительный маршрут; отсутствие завершающего слэша
/// отбрасывает последний сегмент базы при склейке — ровно так же, как в
/// <see cref="DevelopmentEndpoints"/>.
/// </remarks>
public sealed class ProductionEndpointsTests
{
    [Fact]
    public void BaseAddress_IsHttps()
    {
        // Открытый http не пройдёт ни ATS на iOS, ни проверку Play: стенд обязан быть по TLS.
        Assert.StartsWith("https://", ProductionEndpoints.BaseAddress, StringComparison.Ordinal);
    }

    [Fact]
    public void BaseAddress_EndsWithSlash()
    {
        // Без слэша Uri считает «klipp.pro» файлом и выбрасывает хост при склейке с «api/v1/…».
        Assert.EndsWith("/", ProductionEndpoints.BaseAddress, StringComparison.Ordinal);
    }

    [Fact]
    public void BaseAddress_HasNoExplicitPortAndNoPath()
    {
        var uri = new Uri(ProductionEndpoints.BaseAddress);

        Assert.True(uri.IsDefaultPort);
        Assert.Equal("/", uri.AbsolutePath);
    }

    [Fact]
    public void ApiBaseAddress_RelativeRoute_KeepsHostAndVersion()
    {
        // Путь клиента относительный (ApiRoutes.V1), поэтому база отвечает за хост и версию.
        var options = BarberSearchApiOptions.FromBaseAddress(ProductionEndpoints.BaseAddress);

        Assert.Equal(
            "https://klipp.pro/api/v1/barbers",
            new Uri(options.BaseAddress, "api/v1/barbers").ToString());
    }

    [Fact]
    public void SiteBaseAddress_PrivacyPolicy_OpensOnTheSameHost()
    {
        // «Политика» — документ Оператора и живёт на сайте, а не в приложении: тот же origin,
        // что и у API, поэтому правовой адрес собирается из этой же константы.
        var legal = LegalOptions.FromBaseAddress(ProductionEndpoints.BaseAddress);

        Assert.Equal("https://klipp.pro/privacy", legal.PrivacyPolicyUrl.ToString());
    }
}
