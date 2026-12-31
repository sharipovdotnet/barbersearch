using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки клиентского правила имени Telegram: оно повторяет доменное.
/// </summary>
public sealed class TelegramUsernameInputTests
{
    [Theory]
    [InlineData("  @Ivan_Barber  ", "ivan_barber")]
    [InlineData("@a_b", "a_b")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    [InlineData("@@ivan", "@ivan")]
    public void Normalize_Value_StripsWhitespaceAndOneAtSign(string? value, string expected) =>
        Assert.Equal(expected, TelegramUsernameInput.Normalize(value));

    [Theory]
    [InlineData("ivan_barber", true)]
    [InlineData("@Ivan_Barber", true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData(null, true)]
    [InlineData("12345", true)]
    [InlineData("12345678901234567890123456789012", true)]
    [InlineData("ivan", false)]
    [InlineData("иван_барбер", false)]
    [InlineData("ivan-barber", false)]
    [InlineData("ivan barber", false)]
    [InlineData("@@ivan_barber", false)]
    [InlineData("123456789012345678901234567890123", false)]
    public void IsValid_Value_MatchesDomainRule(string? value, bool expected) =>
        Assert.Equal(expected, TelegramUsernameInput.IsValid(value));

    [Fact]
    public void ToCreateValue_Empty_ReturnsNull()
    {
        Assert.Null(TelegramUsernameInput.ToCreateValue("  @  "));
        Assert.Null(TelegramUsernameInput.ToCreateValue("   "));
        Assert.Null(TelegramUsernameInput.ToCreateValue(null));
    }

    [Fact]
    public void ToCreateValue_Valid_ReturnsCanonicalValue() =>
        Assert.Equal("ivan_barber", TelegramUsernameInput.ToCreateValue("  @Ivan_Barber  "));

    [Fact]
    public void ToUpdateValue_Empty_ReturnsEmptyString()
    {
        Assert.Equal(string.Empty, TelegramUsernameInput.ToUpdateValue("   "));
        Assert.Equal(string.Empty, TelegramUsernameInput.ToUpdateValue(null));
    }

    [Fact]
    public void ToUpdateValue_Valid_ReturnsCanonicalValue() =>
        Assert.Equal("ivan_barber", TelegramUsernameInput.ToUpdateValue("  @Ivan_Barber  "));
}
