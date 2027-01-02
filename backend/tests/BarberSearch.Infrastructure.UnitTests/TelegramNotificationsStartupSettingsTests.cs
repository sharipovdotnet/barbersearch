using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Web.Auth;
using BarberSearch.Web.Deployment;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Проверяет чтение и валидацию секции <c>TelegramNotifications</c> в
/// <see cref="StartupSettings"/>: диапазоны чисел, дефолты и независимость от настроек бота.
/// </summary>
/// <remarks>
/// Токен и имя бота не валидируются: пустой бот — штатное выключенное состояние, канал
/// тогда no-op. Хост не запускается, база не нужна.
/// </remarks>
public class TelegramNotificationsStartupSettingsTests
{
    [Fact]
    public void Load_WithEmptyTelegramNotificationsSection_UsesDefaults()
    {
        var keysPath = CreateKeysPath();

        try
        {
            var builder = CreateBuilder(Environments.Development, [], keysPath);

            var settings = StartupSettings.Load(builder.Configuration, builder.Environment);

            Assert.False(settings.TelegramNotifications.Enabled);
            Assert.Equal(
                TelegramNotificationsOptions.DEFAULT_INTERVAL_SECONDS,
                settings.TelegramNotifications.IntervalSeconds);
            Assert.Equal(
                TelegramNotificationsOptions.DEFAULT_BATCH_SIZE,
                settings.TelegramNotifications.BatchSize);
            Assert.Equal(
                TelegramNotificationsOptions.DEFAULT_MAX_ATTEMPTS,
                settings.TelegramNotifications.MaxAttempts);
            Assert.Equal(
                TelegramNotificationsOptions.DEFAULT_RETENTION_DAYS,
                settings.TelegramNotifications.RetentionDays);
        }
        finally
        {
            DeleteKeysPath(keysPath);
        }
    }

    [Fact]
    public void Load_WithTelegramNotificationsSection_ReadsValues()
    {
        var keysPath = CreateKeysPath();

        try
        {
            var builder = CreateBuilder(Environments.Development, new Dictionary<string, string?>
            {
                ["TelegramNotifications:Enabled"] = "true",
                ["TelegramNotifications:IntervalSeconds"] = "15",
                ["TelegramNotifications:BatchSize"] = "50",
                ["TelegramNotifications:MaxAttempts"] = "3",
                ["TelegramNotifications:RetentionDays"] = "14"
            }, keysPath);

            var settings = StartupSettings.Load(builder.Configuration, builder.Environment);

            Assert.True(settings.TelegramNotifications.Enabled);
            Assert.Equal(15, settings.TelegramNotifications.IntervalSeconds);
            Assert.Equal(50, settings.TelegramNotifications.BatchSize);
            Assert.Equal(3, settings.TelegramNotifications.MaxAttempts);
            Assert.Equal(14, settings.TelegramNotifications.RetentionDays);
        }
        finally
        {
            DeleteKeysPath(keysPath);
        }
    }

    [Fact]
    public void Load_WhenEnabledWithoutBot_StillStarts()
    {
        var keysPath = CreateKeysPath();

        try
        {
            var builder = CreateBuilder(Environments.Development, new Dictionary<string, string?>
            {
                ["TelegramNotifications:Enabled"] = "true"
            }, keysPath);

            var settings = StartupSettings.Load(builder.Configuration, builder.Environment);

            Assert.True(settings.TelegramNotifications.Enabled);
            Assert.Equal(
                TelegramNotificationsOptions.DEFAULT_INTERVAL_SECONDS,
                settings.TelegramNotifications.IntervalSeconds);
        }
        finally
        {
            DeleteKeysPath(keysPath);
        }
    }

    [Fact]
    public void Load_WithTheMaximumInterval_IsAccepted()
    {
        // Фиксированное окно 60 минут покрывает максимальный допустимый тик (60 секунд * 60).
        var keysPath = CreateKeysPath();

        try
        {
            var builder = CreateBuilder(Environments.Development, new Dictionary<string, string?>
            {
                ["TelegramNotifications:IntervalSeconds"] = "3600"
            }, keysPath);

            var settings = StartupSettings.Load(builder.Configuration, builder.Environment);

            Assert.Equal(3600, settings.TelegramNotifications.IntervalSeconds);
        }
        finally
        {
            DeleteKeysPath(keysPath);
        }
    }

    [Theory]
    [InlineData("TelegramNotifications:IntervalSeconds", "0")]
    [InlineData("TelegramNotifications:IntervalSeconds", "3601")]
    [InlineData("TelegramNotifications:BatchSize", "0")]
    [InlineData("TelegramNotifications:BatchSize", "1001")]
    [InlineData("TelegramNotifications:MaxAttempts", "0")]
    [InlineData("TelegramNotifications:MaxAttempts", "101")]
    [InlineData("TelegramNotifications:RetentionDays", "0")]
    [InlineData("TelegramNotifications:RetentionDays", "366")]
    [InlineData("TelegramNotifications:BatchSize", "many")]
    public void Load_WithInvalidTelegramNotificationsValue_Throws(string key, string value)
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

    private static WebApplicationBuilder CreateBuilder(
        string environment,
        Dictionary<string, string?> overrides,
        string keysPath)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environment
        });

        // appsettings*.json из Web копируются в вывод тестов; здесь нужна только
        // конфигурация теста, иначе «пустая секция» зависела бы от файла приложения.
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
            // Перец кода входа обязателен для StartupSettings.Load; секция Telegram его не читает.
            ["App:PinPepper"] = "telegram-notifications-startup-settings-pin-pepper-0123456789"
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
            "barbersearch-telegram-startup-settings-tests",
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
