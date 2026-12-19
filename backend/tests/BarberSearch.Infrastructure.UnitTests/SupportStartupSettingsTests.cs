using System.Text.Json;
using BarberSearch.Application.SupportRequests;
using BarberSearch.Web.Auth;
using BarberSearch.Web.Deployment;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Проверяет валидацию секции <c>Support</c> в <see cref="StartupSettings"/> и значения
/// поставляемого <c>appsettings.json</c>.
/// </summary>
public class SupportStartupSettingsTests
{
    private const string PIN_PEPPER = "support-startup-tests-pin-pepper-0123456789";

    [Fact]
    public void Load_WithEmptySupportSection_UsesDefaultsAndPingDisabled()
    {
        var keysPath = CreateKeysPath();

        try
        {
            var builder = CreateBuilder(Environments.Development, [], keysPath);

            var settings = StartupSettings.Load(builder.Configuration, builder.Environment);

            Assert.Equal(0, settings.Support.TelegramChatId);
            Assert.False(settings.Support.IsTelegramPingEnabled);
            Assert.Equal(
                SupportOptions.DEFAULT_RETENTION_DAYS,
                settings.Support.RetentionDays);
            Assert.Equal(
                SupportOptions.DEFAULT_CLEANUP_INTERVAL_MINUTES,
                settings.Support.CleanupIntervalMinutes);
        }
        finally
        {
            DeleteKeysPath(keysPath);
        }
    }

    [Fact]
    public void Load_WithSupportSection_ReadsChatIdRetentionAndInterval()
    {
        var keysPath = CreateKeysPath();

        try
        {
            var builder = CreateBuilder(Environments.Development, new Dictionary<string, string?>
            {
                ["Support:TelegramChatId"] = "-1001234567890",
                ["Support:RetentionDays"] = "30",
                ["Support:CleanupIntervalMinutes"] = "15"
            }, keysPath);

            var settings = StartupSettings.Load(builder.Configuration, builder.Environment);

            Assert.Equal(-1001234567890, settings.Support.TelegramChatId);
            Assert.True(settings.Support.IsTelegramPingEnabled);
            Assert.Equal(30, settings.Support.RetentionDays);
            Assert.Equal(15, settings.Support.CleanupIntervalMinutes);
        }
        finally
        {
            DeleteKeysPath(keysPath);
        }
    }

    [Fact]
    public void Load_WithEmptyChatIdValue_DisablesPing()
    {
        var keysPath = CreateKeysPath();

        try
        {
            var builder = CreateBuilder(Environments.Development, new Dictionary<string, string?>
            {
                ["Support:TelegramChatId"] = string.Empty
            }, keysPath);

            var settings = StartupSettings.Load(builder.Configuration, builder.Environment);

            Assert.Equal(0, settings.Support.TelegramChatId);
            Assert.False(settings.Support.IsTelegramPingEnabled);
        }
        finally
        {
            DeleteKeysPath(keysPath);
        }
    }

    [Theory]
    [InlineData("Support:RetentionDays", "0")]
    [InlineData("Support:RetentionDays", "3651")]
    [InlineData("Support:RetentionDays", "many")]
    [InlineData("Support:CleanupIntervalMinutes", "0")]
    [InlineData("Support:CleanupIntervalMinutes", "1441")]
    [InlineData("Support:CleanupIntervalMinutes", "many")]
    [InlineData("Support:TelegramChatId", "not-a-number")]
    public void Load_WithInvalidSupportValue_ThrowsNamingTheKey(string key, string value)
    {
        var keysPath = CreateKeysPath();

        try
        {
            var builder = CreateBuilder(Environments.Development, new Dictionary<string, string?>
            {
                [key] = value
            }, keysPath);

            var exception = Assert.Throws<InvalidOperationException>(
                () => StartupSettings.Load(builder.Configuration, builder.Environment));

            Assert.Contains(key, exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteKeysPath(keysPath);
        }
    }

    [Fact]
    public void Load_WithNonNumericChatId_DoesNotPrintTheValue()
    {
        var keysPath = CreateKeysPath();
        const string SENTINEL = "chat-id-secret-sentinel";

        try
        {
            var builder = CreateBuilder(Environments.Development, new Dictionary<string, string?>
            {
                ["Support:TelegramChatId"] = SENTINEL
            }, keysPath);

            var exception = Assert.Throws<InvalidOperationException>(
                () => StartupSettings.Load(builder.Configuration, builder.Environment));

            Assert.Contains("Support:TelegramChatId", exception.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(SENTINEL, exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteKeysPath(keysPath);
        }
    }

    [Fact]
    public void ShippedAppSettings_ContainsSupportDefaults()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var support = document.RootElement.GetProperty("Support");

        Assert.Equal(0, support.GetProperty("TelegramChatId").GetInt64());
        Assert.Equal(365, support.GetProperty("RetentionDays").GetInt32());
        Assert.Equal(60, support.GetProperty("CleanupIntervalMinutes").GetInt32());
    }

    private static WebApplicationBuilder CreateBuilder(
        string environment,
        Dictionary<string, string?> overrides,
        string keysPath)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environment
        });

        builder.Configuration.Sources.Clear();

        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] =
                "Host=127.0.0.1;Port=59999;Database=missing;Username=postgres;Password=postgres;Timeout=1",
            ["Auth:SigningKey"] = new string('s', AuthOptions.MIN_SIGNING_KEY_LENGTH),
            ["Auth:Issuer"] = "BarberSearch",
            ["Auth:Audience"] = "BarberSearch.Api",
            ["Auth:AccessTokenMinutes"] = "15",
            ["Auth:RefreshTokenDays"] = "14",
            ["Auth:CookieHours"] = "8",
            ["Auth:CookieSameSite"] = "Lax",
            ["Auth:ClockSkewSeconds"] = "30",
            ["DataProtection:KeysPath"] = keysPath,
            ["App:PinPepper"] = PIN_PEPPER
        };

        foreach (var (key, value) in overrides)
        {
            values[key] = value;
        }

        builder.Configuration.AddInMemoryCollection(values);

        return builder;
    }

    private static string CreateKeysPath()
    {
        var keysPath = Path.Combine(
            Path.GetTempPath(),
            "barbersearch-support-startup-tests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(keysPath);

        return keysPath;
    }

    private static void DeleteKeysPath(string keysPath)
    {
        if (Directory.Exists(keysPath))
        {
            Directory.Delete(keysPath, recursive: true);
        }
    }
}
