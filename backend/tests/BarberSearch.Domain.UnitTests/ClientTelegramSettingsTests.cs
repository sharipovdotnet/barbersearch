using BarberSearch.Domain.TelegramNotifications;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Настройки клиентского Telegram-чата: значения по умолчанию, привязка и отвязка чата,
/// одноразовый код привязки и идемпотентность переходов.
/// </summary>
public class ClientTelegramSettingsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static readonly string ValidHash = new('a', 64);

    [Fact]
    public void CreateDefault_StartsWithoutChatOrCode()
    {
        var result = ClientTelegramSettings.CreateDefault(Guid.CreateVersion7());

        Assert.True(result.IsSuccess);

        var settings = result.Value;

        Assert.NotEqual(Guid.Empty, settings.UserId);
        Assert.False(settings.IsTelegramLinked);
        Assert.Null(settings.TelegramChatId);
        Assert.Null(settings.TelegramLinkedAt);
        Assert.Null(settings.TelegramLinkCodeHash);
        Assert.Null(settings.TelegramLinkCodeExpiresAt);
        Assert.NotEqual(default, settings.UpdatedAt);
    }

    [Fact]
    public void CreateDefault_WithoutOwner_ReturnsValidationFailure()
    {
        var result = ClientTelegramSettings.CreateDefault(Guid.Empty);

        Assert.True(result.IsFailure);
        Assert.Equal("clientTelegramSettings.create.userId", result.Error.Errors[0].Code);
        Assert.Equal(ErrorType.VALIDATION, result.Error.Errors[0].Type);
    }

    [Fact]
    public void LinkTelegram_SetsChatAndLinkedAt()
    {
        var settings = CreateSettings();

        var result = settings.LinkTelegram(123456, Now);

        Assert.True(result.IsSuccess);
        Assert.True(settings.IsTelegramLinked);
        Assert.Equal(123456, settings.TelegramChatId);
        Assert.Equal(Now, settings.TelegramLinkedAt);
    }

    [Fact]
    public void LinkTelegram_WithZeroChat_ReturnsValidationFailureAndKeepsState()
    {
        var settings = CreateSettings();

        var result = settings.LinkTelegram(0, Now);

        Assert.True(result.IsFailure);
        Assert.Equal(
            "clientTelegramSettings.linkTelegram.chatId",
            result.Error.Errors[0].Code);
        Assert.False(settings.IsTelegramLinked);
        Assert.Null(settings.TelegramChatId);
    }

    [Fact]
    public void LinkTelegram_ClearsTheUsedCode()
    {
        var settings = CreateSettings();
        Assert.True(settings.IssueTelegramCode(ValidHash, Now.AddMinutes(10)).IsSuccess);

        Assert.True(settings.LinkTelegram(42, Now).IsSuccess);

        Assert.Null(settings.TelegramLinkCodeHash);
        Assert.Null(settings.TelegramLinkCodeExpiresAt);
        Assert.True(settings.IsTelegramLinked);
    }

    [Fact]
    public void UnlinkTelegram_ClearsChatAndCodeAndIsIdempotent()
    {
        var settings = CreateSettings();
        Assert.True(settings.IssueTelegramCode(ValidHash, Now.AddMinutes(10)).IsSuccess);
        Assert.True(settings.LinkTelegram(42, Now).IsSuccess);
        Assert.True(settings.IssueTelegramCode(ValidHash, Now.AddMinutes(10)).IsSuccess);

        var first = settings.UnlinkTelegram();
        var second = settings.UnlinkTelegram();

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.False(settings.IsTelegramLinked);
        Assert.Null(settings.TelegramChatId);
        Assert.Null(settings.TelegramLinkedAt);
        Assert.Null(settings.TelegramLinkCodeHash);
        Assert.Null(settings.TelegramLinkCodeExpiresAt);
    }

    [Fact]
    public void UnlinkTelegram_WhenOnlyACodeIsIssued_ClearsTheCode()
    {
        var settings = CreateSettings();
        Assert.True(settings.IssueTelegramCode(ValidHash, Now.AddMinutes(10)).IsSuccess);

        var result = settings.UnlinkTelegram();

        Assert.True(result.IsSuccess);
        Assert.Null(settings.TelegramLinkCodeHash);
        Assert.Null(settings.TelegramLinkCodeExpiresAt);
    }

    [Fact]
    public void IssueTelegramCode_StoresHashAndExpiry()
    {
        var settings = CreateSettings();
        var expiresAt = Now.AddMinutes(10);

        var result = settings.IssueTelegramCode(ValidHash, expiresAt);

        Assert.True(result.IsSuccess);
        Assert.Equal(ValidHash, settings.TelegramLinkCodeHash);
        Assert.Equal(expiresAt, settings.TelegramLinkCodeExpiresAt);
        Assert.False(settings.IsTelegramLinked);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void IssueTelegramCode_WithInvalidHash_ReturnsHashCode(string hash)
    {
        var settings = CreateSettings();

        var result = settings.IssueTelegramCode(hash, Now.AddMinutes(10));

        Assert.True(result.IsFailure);
        Assert.Equal(
            "clientTelegramSettings.issueTelegramCode.hash",
            result.Error.Errors[0].Code);
        Assert.Null(settings.TelegramLinkCodeHash);
    }

    [Fact]
    public void IssueTelegramCode_WithoutExpiry_ReturnsExpiresAtCode()
    {
        var settings = CreateSettings();

        var result = settings.IssueTelegramCode(ValidHash, default);

        Assert.True(result.IsFailure);
        Assert.Equal(
            "clientTelegramSettings.issueTelegramCode.expiresAt",
            result.Error.Errors[0].Code);
        Assert.Null(settings.TelegramLinkCodeExpiresAt);
    }

    [Fact]
    public void IssueTelegramCode_WithInvalidHashAndExpiry_CollectsBothErrors()
    {
        var settings = CreateSettings();

        var result = settings.IssueTelegramCode("abc", default);

        Assert.True(result.IsFailure);
        Assert.Equal(2, result.Error.Errors.Count);
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "clientTelegramSettings.issueTelegramCode.hash");
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "clientTelegramSettings.issueTelegramCode.expiresAt");
    }

    [Fact]
    public void ClearTelegramCode_KeepsTheLinkAndIsIdempotent()
    {
        var settings = CreateSettings();
        Assert.True(settings.LinkTelegram(42, Now).IsSuccess);
        Assert.True(settings.IssueTelegramCode(ValidHash, Now.AddMinutes(10)).IsSuccess);

        var first = settings.ClearTelegramCode();
        var second = settings.ClearTelegramCode();

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Null(settings.TelegramLinkCodeHash);
        Assert.Null(settings.TelegramLinkCodeExpiresAt);
        Assert.True(settings.IsTelegramLinked);
        Assert.Equal(42, settings.TelegramChatId);
    }

    private static ClientTelegramSettings CreateSettings()
        => ClientTelegramSettings.CreateDefault(Guid.CreateVersion7()).Value;
}
