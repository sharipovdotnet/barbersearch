using BarberSearch.Application.Notifications;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Application.TelegramVerifications;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Маршрутизация <c>/start {code}</c>: 32 символа — барберская привязка, 33 с <c>C</c> —
/// клиентская, 33 с <c>V</c> — подтверждение имени, остальное — барберский обработчик.
/// </summary>
public class TelegramBotCommandRouterTests
{
    private const string BarberCode = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Route_WithoutCode_ReturnsNone(string? code)
    {
        Assert.Equal(TelegramBotCommand.None, TelegramBotCommandRouter.Route(code));
    }

    [Fact]
    public void Route_With32CharCode_ReturnsLinkBarber()
    {
        Assert.Equal(
            TelegramBotCommand.LinkBarber,
            TelegramBotCommandRouter.Route(BarberCode));
    }

    [Fact]
    public void Route_WithClientCode_ReturnsLinkClient()
    {
        var code = TelegramClientLinkCode.PREFIX + BarberCode;

        Assert.Equal(TelegramBotCommand.LinkClient, TelegramBotCommandRouter.Route(code));
        Assert.Equal(
            TelegramBotCommand.LinkClient,
            TelegramBotCommandRouter.Route($"  {code.ToLowerInvariant()}  "));
    }

    [Fact]
    public void Route_WithVerificationCode_ReturnsVerifyUsername()
    {
        var code = TelegramVerificationCode.PREFIX + BarberCode;

        Assert.Equal(
            TelegramBotCommand.VerifyUsername,
            TelegramBotCommandRouter.Route(code));
        Assert.Equal(
            TelegramBotCommand.VerifyUsername,
            TelegramBotCommandRouter.Route($"  {code.ToLowerInvariant()}  "));
    }

    [Theory]
    [InlineData("XAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("CAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("VAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("UNKNOWNCODE")]
    [InlineData("C")]
    public void Route_WithUnknownSyntax_ReturnsLinkBarberForBackwardCompatibility(string code)
    {
        Assert.Equal(TelegramBotCommand.LinkBarber, TelegramBotCommandRouter.Route(code));
    }

    [Fact]
    public void GeneratedCodes_RouteToTheirOwnHandlers()
    {
        for (var index = 0; index < 100; index++)
        {
            var body = TelegramLinkCode.Generate();

            Assert.Equal(
                TelegramBotCommand.LinkBarber,
                TelegramBotCommandRouter.Route(body));
            Assert.Equal(
                TelegramBotCommand.LinkClient,
                TelegramBotCommandRouter.Route(TelegramClientLinkCode.PREFIX + body));
            Assert.Equal(
                TelegramBotCommand.VerifyUsername,
                TelegramBotCommandRouter.Route(TelegramVerificationCode.PREFIX + body));
        }
    }
}
