using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Domain;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Настройки Telegram-канала: значения по умолчанию выключены и совпадают с документом,
/// окно напоминания фиксировано, секция читается из <c>TelegramNotifications</c>.
/// </summary>
public class TelegramNotificationsOptionsTests
{
    [Fact]
    public void Defaults_AreDisabledWithTheDocumentedLimits()
    {
        var options = new TelegramNotificationsOptions();

        Assert.Equal("TelegramNotifications", TelegramNotificationsOptions.SECTION);
        Assert.False(options.Enabled);
        Assert.Equal(60, options.IntervalSeconds);
        Assert.Equal(20, options.BatchSize);
        Assert.Equal(5, options.MaxAttempts);
        Assert.Equal(30, options.RetentionDays);
        Assert.Equal(60, TelegramNotificationsOptions.REMINDER_LEAD_MINUTES);
        Assert.Equal(Constants.MAX_NOTIFICATION_DELIVERY_ATTEMPTS, options.MaxAttempts);
    }

    [Fact]
    public void Constants_MatchTheDefaults()
    {
        Assert.Equal(60, TelegramNotificationsOptions.DEFAULT_INTERVAL_SECONDS);
        Assert.Equal(20, TelegramNotificationsOptions.DEFAULT_BATCH_SIZE);
        Assert.Equal(5, TelegramNotificationsOptions.DEFAULT_MAX_ATTEMPTS);
        Assert.Equal(30, TelegramNotificationsOptions.DEFAULT_RETENTION_DAYS);
    }
}
