using BarberSearch.Mobile.Core.Navigation;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки адресов кабинета мастера.
/// </summary>
/// <remarks>
/// Сравнение решает, гасить ли страницу на переходе Shell: push самого кабинета — это его
/// появление, а не уход с него. Поэтому проверяются и полный адрес с местом в стеке
/// «Профиля», и относительный маршрут, и адрес дочернего экрана поверх кабинета.
/// </remarks>
public sealed class BarberCabinetRoutesTests
{
    [Fact]
    public void IsCabinetLocation_AbsoluteProfilePath_ReturnsTrue()
    {
        Assert.True(BarberCabinetRoutes.IsCabinetLocation("//profile/barber-cabinet"));
    }

    [Fact]
    public void IsCabinetLocation_RelativeRoute_ReturnsTrue()
    {
        Assert.True(BarberCabinetRoutes.IsCabinetLocation(BarberCabinetRoutes.Cabinet));
    }

    [Fact]
    public void IsCabinetLocation_TrailingSlash_ReturnsTrue()
    {
        Assert.True(BarberCabinetRoutes.IsCabinetLocation("//profile/barber-cabinet/"));
    }

    [Theory]
    [InlineData("//profile/barber-cabinet/barber-booking-note")]
    [InlineData("//profile/barber-cabinet/barber-notifications")]
    [InlineData("//profile/barber-cabinet/barber-salon-add")]
    [InlineData("//profile/barber-cabinet/barber-statistics")]
    public void IsCabinetLocation_ChildPageOverCabinet_ReturnsFalse(string location)
    {
        Assert.False(BarberCabinetRoutes.IsCabinetLocation(location));
    }

    [Fact]
    public void Statistics_IsChildRouteOfCabinet()
    {
        Assert.Equal("barber-statistics", BarberCabinetRoutes.Statistics);
        Assert.False(
            BarberCabinetRoutes.IsCabinetLocation("//profile/barber-cabinet/barber-statistics"));
    }

    [Theory]
    [InlineData("//bookings")]
    [InlineData("//profile")]
    [InlineData("barber-cabinet-extra")]
    [InlineData("barber-cabinet/child")]
    public void IsCabinetLocation_AnotherPage_ReturnsFalse(string location)
    {
        Assert.False(BarberCabinetRoutes.IsCabinetLocation(location));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void IsCabinetLocation_MissingLocation_ReturnsFalse(string? location)
    {
        Assert.False(BarberCabinetRoutes.IsCabinetLocation(location));
    }
}
