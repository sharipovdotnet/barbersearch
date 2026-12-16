using BarberSearch.Infrastructure.Telegram;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Настройки Telegram: канал настроен только при токене и имени бота, а ссылка привязки
/// нормализует ведущий <c>@</c> и всегда ведёт на <c>t.me</c>.
/// </summary>
public class TelegramOptionsTests
{
    [Fact]
    public void IsConfigured_RequiresBothTokenAndUsername()
    {
        Assert.True(new TelegramOptions
        {
            BotToken = "123456:test",
            BotUsername = "barbersearch_bot"
        }.IsConfigured);

        Assert.False(new TelegramOptions { BotToken = "123456:test" }.IsConfigured);
        Assert.False(new TelegramOptions { BotUsername = "barbersearch_bot" }.IsConfigured);
        Assert.False(new TelegramOptions { BotToken = " ", BotUsername = " " }.IsConfigured);
    }

    [Fact]
    public void Defaults_AreNotConfigured()
    {
        var options = new TelegramOptions();

        Assert.False(options.IsConfigured);
        Assert.Null(options.BotToken);
        Assert.Null(options.BotUsername);
        Assert.Null(options.WebhookSecret);
        Assert.Null(options.UpdateMode);
        Assert.Null(options.ApiIpAddress);
        Assert.Equal(TelegramUpdateMode.Webhook, options.UpdateModeValue);
    }

    [Fact]
    public void BuildDeepLink_StripsLeadingAt()
    {
        var options = new TelegramOptions
        {
            BotToken = "123456:test",
            BotUsername = " @barbersearch_bot "
        };

        var link = options.BuildDeepLink("ABCDEF");

        Assert.Equal("https://t.me/barbersearch_bot?start=ABCDEF", link);
    }

    [Fact]
    public void BuildDeepLink_WithoutBotUsername_Throws()
    {
        var options = new TelegramOptions { BotToken = "123456:test" };

        Assert.Throws<InvalidOperationException>(() => options.BuildDeepLink("ABCDEF"));
    }

    [Theory]
    [InlineData(null, TelegramUpdateMode.Webhook)]
    [InlineData("", TelegramUpdateMode.Webhook)]
    [InlineData("   ", TelegramUpdateMode.Webhook)]
    [InlineData("webhook", TelegramUpdateMode.Webhook)]
    [InlineData("WEBHOOK", TelegramUpdateMode.Webhook)]
    [InlineData("polling", TelegramUpdateMode.Polling)]
    [InlineData(" PollinG ", TelegramUpdateMode.Polling)]
    public void UpdateMode_defaults_to_webhook_and_accepts_allowed_values_case_insensitively(
        string? value,
        TelegramUpdateMode expected)
    {
        Assert.Equal(expected, TelegramOptions.ParseUpdateMode(value));
        Assert.Equal(
            expected,
            new TelegramOptions { UpdateMode = value }.UpdateModeValue);
    }

    [Theory]
    [InlineData("poll")]
    [InlineData("webhooks")]
    [InlineData("true")]
    [InlineData("web hook")]
    [InlineData("getUpdates")]
    public void UpdateMode_rejects_unknown_values_with_the_key_in_message(string value)
    {
        var options = new TelegramOptions { UpdateMode = value };

        var exception = Assert.Throws<InvalidOperationException>(() => options.UpdateModeValue);

        Assert.Contains("Telegram:UpdateMode", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Polling_mode_does_not_require_webhook_secret()
    {
        var options = new TelegramOptions
        {
            BotToken = "123456:test",
            BotUsername = "barbersearch_bot",
            UpdateMode = "polling"
        };

        Assert.True(options.IsConfigured);
        Assert.Equal(TelegramUpdateMode.Polling, options.UpdateModeValue);
        Assert.Null(options.WebhookSecret);
    }
}
