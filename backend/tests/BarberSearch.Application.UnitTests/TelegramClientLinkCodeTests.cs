using System.Security.Cryptography;
using System.Text;
using BarberSearch.Application.Notifications;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Application.TelegramVerifications;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Клиентский код привязки Telegram: префикс и длина отличают его от барберского кода и
/// подтверждения имени, хеш считается по нормализованному значению и не пересекается с ними.
/// </summary>
public class TelegramClientLinkCodeTests
{
    [Fact]
    public void Generate_ProducesPrefixedBase32Code()
    {
        var code = TelegramClientLinkCode.Generate();

        Assert.Equal(TelegramClientLinkCode.LENGTH, code.Length);
        Assert.Equal(33, TelegramClientLinkCode.LENGTH);
        Assert.StartsWith(TelegramClientLinkCode.PREFIX, code, StringComparison.Ordinal);
        Assert.All(code[TelegramClientLinkCode.PREFIX.Length..], symbol =>
            Assert.Contains(symbol, "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567"));
        Assert.NotEqual(code, TelegramClientLinkCode.Generate());
    }

    [Fact]
    public void Hash_IsTheLowerCaseSha256OfTheNormalizedCode()
    {
        var code = TelegramClientLinkCode.Generate();
        var expected = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(code)));

        var hash = TelegramClientLinkCode.Hash(code);

        Assert.Equal(expected, hash);
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash.ToLowerInvariant(), hash);
    }

    [Fact]
    public void Hash_NormalizesCaseAndSurroundingSpaces()
    {
        var code = TelegramClientLinkCode.Generate();

        Assert.Equal(
            TelegramClientLinkCode.Hash(code),
            TelegramClientLinkCode.Hash($"  {code.ToLowerInvariant()}  "));
    }

    [Fact]
    public void ClientCodeHash_DiffersFromLinkCodeHashAndVerificationCodeHash()
    {
        var body = TelegramLinkCode.Generate();
        var clientCode = TelegramClientLinkCode.PREFIX + body;
        var verificationCode = TelegramVerificationCode.PREFIX + body;

        Assert.NotEqual(TelegramLinkCode.Hash(body), TelegramClientLinkCode.Hash(clientCode));
        Assert.NotEqual(
            TelegramVerificationCode.Hash(verificationCode),
            TelegramClientLinkCode.Hash(clientCode));
    }

    [Fact]
    public void IsClientLinkCode_RequiresPrefixAndLength()
    {
        var code = TelegramClientLinkCode.Generate();

        Assert.True(TelegramClientLinkCode.IsClientLinkCode(code));
        Assert.True(TelegramClientLinkCode.IsClientLinkCode($"  {code.ToLowerInvariant()}  "));
        Assert.False(TelegramClientLinkCode.IsClientLinkCode(null));
        Assert.False(TelegramClientLinkCode.IsClientLinkCode(string.Empty));
        Assert.False(TelegramClientLinkCode.IsClientLinkCode("   "));
        Assert.False(TelegramClientLinkCode.IsClientLinkCode(code[..^1]));
        Assert.False(TelegramClientLinkCode.IsClientLinkCode(code + "A"));
        Assert.False(TelegramClientLinkCode.IsClientLinkCode("X" + code[1..]));
    }

    [Fact]
    public void LinkAndVerificationCodes_AreNeverClientLinkCodes()
    {
        for (var index = 0; index < 100; index++)
        {
            var body = TelegramLinkCode.Generate();
            var verificationCode = TelegramVerificationCode.PREFIX + body;
            var barberCode = body;

            Assert.False(TelegramClientLinkCode.IsClientLinkCode(body));
            Assert.False(TelegramClientLinkCode.IsClientLinkCode(verificationCode));
            Assert.True(TelegramClientLinkCode.IsClientLinkCode(
                TelegramClientLinkCode.PREFIX + barberCode));
        }
    }
}
