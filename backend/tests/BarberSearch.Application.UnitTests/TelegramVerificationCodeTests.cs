using BarberSearch.Application.Notifications;
using BarberSearch.Application.TelegramVerifications;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Код подтверждения имени Telegram: префикс и длина отличают его от кода привязки,
/// хеш считается по нормализованному значению и не совпадает с хешем кода привязки.
/// </summary>
public class TelegramVerificationCodeTests
{
    [Fact]
    public void Generate_ProducesPrefixedBase32Code()
    {
        var code = TelegramVerificationCode.Generate();

        Assert.Equal(TelegramVerificationCode.LENGTH, code.Length);
        Assert.StartsWith(TelegramVerificationCode.PREFIX, code, StringComparison.Ordinal);
        Assert.All(code[TelegramVerificationCode.PREFIX.Length..], symbol =>
            Assert.Contains(symbol, "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567"));
        Assert.NotEqual(code, TelegramVerificationCode.Generate());
    }

    [Fact]
    public void Hash_NormalizesCaseAndSurroundingSpaces()
    {
        var code = TelegramVerificationCode.Generate();

        Assert.Equal(
            TelegramVerificationCode.Hash(code),
            TelegramVerificationCode.Hash($"  {code.ToLowerInvariant()}  "));
        Assert.Equal(64, TelegramVerificationCode.Hash(code).Length);
    }

    [Fact]
    public void VerificationCodeHash_DiffersFromLinkCodeHash()
    {
        var linkCode = TelegramLinkCode.Generate();
        var verificationCode = TelegramVerificationCode.PREFIX + linkCode;

        Assert.NotEqual(
            TelegramLinkCode.Hash(linkCode),
            TelegramVerificationCode.Hash(verificationCode));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("V", false)]
    [InlineData("VAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", false)]
    [InlineData("VAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", true)]
    [InlineData(" vaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa ", true)]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", false)]
    public void IsVerificationCode_RequiresPrefixAndLength(string? code, bool expected)
    {
        Assert.Equal(expected, TelegramVerificationCode.IsVerificationCode(code));
    }

    [Fact]
    public void LinkCode_IsNeverAVerificationCode()
    {
        for (var index = 0; index < 100; index++)
        {
            Assert.False(TelegramVerificationCode.IsVerificationCode(TelegramLinkCode.Generate()));
        }
    }
}
