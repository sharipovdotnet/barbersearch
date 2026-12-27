using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки текстов карточки визита на «Главной»: остаток, запасное время и подписи.
/// </summary>
public sealed class BarberCabinetTextTests
{
    private static readonly TimeZoneInfo PlusFive = TimeZoneInfo.CreateCustomTimeZone(
        "Test/Plus5",
        TimeSpan.FromHours(5),
        "Тест +5",
        "Тест +5");

    [Fact]
    public void HeroTiming_BeyondCountdownHorizon_UsesSalonStartTime()
    {
        var now = new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);
        var startAt = now.AddDays(8).AddHours(3).AddMinutes(30);

        Assert.Equal(
            "18:30",
            BarberCabinetText.HeroTiming(startAt, startAt.AddHours(1), now, PlusFive));
    }

    [Fact]
    public void HeroClient_WhitespaceName_FallsBackToClient()
    {
        Assert.Equal("Клиент", BarberCabinetText.HeroClient("   "));
        Assert.Equal("Иван Петров", BarberCabinetText.HeroClient(" Иван Петров "));
    }

    [Fact]
    public void HeroMeta_ServiceAndSalon_JoinedWithMiddleDot()
    {
        Assert.Equal("Стрижка · Klipp", BarberCabinetText.HeroMeta("Стрижка", "Klipp"));
        Assert.Equal("Стрижка", BarberCabinetText.HeroMeta(" Стрижка ", "   "));
    }
}
