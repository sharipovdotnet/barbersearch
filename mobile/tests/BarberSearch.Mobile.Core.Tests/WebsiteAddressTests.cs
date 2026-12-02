using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки адреса сайта: схема необязательна, но домен обязан иметь настоящую зону,
/// а перед отправкой адрес становится абсолютным.
/// </summary>
public sealed class WebsiteAddressTests
{
    [Theory]
    [InlineData("example.ru")]
    [InlineData("www.example.com")]
    [InlineData("https://example.ru")]
    [InlineData("http://example.ru")]
    [InlineData("HTTPS://EXAMPLE.RU")]
    [InlineData("example.ru/path?page=1#contacts")]
    [InlineData("пример.рф")]
    [InlineData("xn--80ak6aa92e.xn--p1ai")]
    public void IsValid_DomainWithZone_ReturnsTrue(string value)
        => Assert.True(WebsiteAddress.IsValid(value));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("example")]
    [InlineData("example.")]
    [InlineData(".ru")]
    [InlineData("example.c")]
    [InlineData("ftp://example.ru")]
    [InlineData("example .ru")]
    [InlineData("example..ru")]
    [InlineData("-example.ru")]
    [InlineData("example-.ru")]
    [InlineData("user@example.ru")]
    [InlineData("https://user@example.ru")]
    [InlineData("http://")]
    [InlineData("example.123")]
    [InlineData("example.xn--")]
    public void IsValid_NotDomainWithZone_ReturnsFalse(string? value)
        => Assert.False(WebsiteAddress.IsValid(value));

    [Fact]
    public void IsValid_TooLongAddress_ReturnsFalse()
        => Assert.False(WebsiteAddress.IsValid(
            string.Concat("https://", new string('a', WebsiteAddress.MaxLength))));

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("example.ru", "https://example.ru")]
    [InlineData("  example.ru  ", "https://example.ru")]
    [InlineData("https://example.ru", "https://example.ru")]
    [InlineData("http://example.ru", "http://example.ru")]
    [InlineData("example.ru/path", "https://example.ru/path")]
    public void Normalize_Value_ReturnsAbsoluteAddress(string? value, string? expected)
        => Assert.Equal(expected, WebsiteAddress.Normalize(value));
}
