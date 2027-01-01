using BarberSearch.Application.Notifications;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.TelegramNotifications;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Ретраи и отвязка Telegram-очереди на реальной PostgreSQL: <c>400/403</c> даёт
/// <c>Skipped</c> и снимает чат, временная ошибка повторяется с расписанием 1/5/15 минут
/// до пяти попыток, а суточная уборка удаляет строки старше ретенции, не трогая настройки.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class TelegramNotificationRetryTests
{
    private const string SalonTimeZone = "Europe/Berlin";

    private const long ClientChatId = 987_654_321_987;

    private const long BarberChatId = 555_000_111_222;

    private readonly PostgresFixture _database;

    public TelegramNotificationRetryTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task ChatUnavailable_MarksSkippedAndUnlinksTheClientChat()
    {
        var sender = new ScriptedTelegramSender
        {
            DefaultResult = ScriptedTelegramSender.ChatUnavailable()
        };
        await using var app = await StartAsync(sender);
        var data = new TestData(app);
        var telegram = new TelegramIntegrationTestData(app);
        var barber = await data.CreateBookableBarberAsync("Telegram Retry Client Barber");
        var customer = await app.CreateUserAsync(CustomerEmail("client-unavailable"));
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddDays(2),
            BookingStatus.Confirmed);
        await telegram.SeedClientSettingsAsync(customer.Id, ClientChatId);
        await telegram.AddNotificationAsync(CreateNotification(
            customer.Id,
            booking,
            TelegramNotificationKind.Reminder));

        var first = await telegram.RunTickAsync();

        Assert.Equal(0, first.Created);
        Assert.Equal(0, first.Sent);
        Assert.Equal(1, first.Skipped);
        Assert.Equal(0, first.Failed);

        var row = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(TelegramNotificationDelivery.Skipped, row.Delivery);
        Assert.Equal("telegram chat is unavailable", row.LastError);
        Assert.Equal(0, row.DeliveryAttempts);
        Assert.Null(row.NextAttemptAt);
        Assert.Single(sender.Messages);

        var settings = await telegram.FindClientSettingsAsync(customer.Id);
        Assert.NotNull(settings);
        Assert.Null(settings.TelegramChatId);
        Assert.False(settings.IsTelegramLinked);

        // В мёртвый чат повторно не пишем.
        var second = await telegram.RunTickAsync();

        Assert.Equal(0, second.Skipped);
        Assert.Equal(0, second.Failed);
        Assert.Single(sender.Messages);
        Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task ChatUnavailable_ForBarberEvent_UnlinksTheBarberChatOnly()
    {
        var sender = new ScriptedTelegramSender
        {
            DefaultResult = ScriptedTelegramSender.ChatUnavailable()
        };
        await using var app = await StartAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);
        var barber = await data.CreateBookableBarberAsync("Telegram Retry Barber");
        var customer = await app.CreateUserAsync(CustomerEmail("barber-unavailable"));
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddDays(2),
            BookingStatus.Pending);
        await telegram.SeedClientSettingsAsync(customer.Id, ClientChatId);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: BarberChatId);
        await telegram.AddNotificationAsync(CreateNotification(
            barber.User.Id,
            booking,
            TelegramNotificationKind.BarberBookingCreated));

        var result = await telegram.RunTickAsync();

        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, result.Sent);

        var row = Assert.Single(await telegram.GetNotificationsAsync(barber.User.Id));
        Assert.Equal(TelegramNotificationDelivery.Skipped, row.Delivery);
        Assert.Equal("telegram chat is unavailable", row.LastError);

        var barberSettings = await notifications.FindSettingsAsync(barber.User.Id);
        Assert.NotNull(barberSettings);
        Assert.Null(barberSettings.TelegramChatId);

        var clientSettings = await telegram.FindClientSettingsAsync(customer.Id);
        Assert.NotNull(clientSettings);
        Assert.Equal(ClientChatId, clientSettings.TelegramChatId);
    }

    [Fact(Timeout = 180_000)]
    public async Task TemporaryFailure_RetriesWithBackoffAndStopsAfterFiveAttempts()
    {
        var clock = new MutableTimeProvider();
        var sender = new ScriptedTelegramSender
        {
            DefaultResult = ScriptedTelegramSender.TemporaryFailure()
        };
        await using var app = await StartAsync(sender, clock);
        var data = new TestData(app);
        var telegram = new TelegramIntegrationTestData(app);
        var barber = await data.CreateBookableBarberAsync("Telegram Retry Backoff Barber");
        var customer = await app.CreateUserAsync(CustomerEmail("backoff"));
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddDays(2),
            BookingStatus.Confirmed);
        await telegram.SeedClientSettingsAsync(customer.Id, ClientChatId);
        await telegram.AddNotificationAsync(CreateNotification(
            customer.Id,
            booking,
            TelegramNotificationKind.Reminder));

        var now = clock.UtcNow;
        var first = await telegram.RunTickAsync();

        Assert.Equal(1, first.Failed);
        var row = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(TelegramNotificationDelivery.Pending, row.Delivery);
        Assert.Equal(1, row.DeliveryAttempts);
        AssertClose(now.AddMinutes(1), row.NextAttemptAt);
        Assert.Equal("notification.telegram.send", row.LastError);
        Assert.Single(sender.Messages);

        // Время повтора ещё не наступило: строка не берётся в пачку.
        var tooEarly = await telegram.RunTickAsync();

        Assert.Equal(0, tooEarly.Failed);
        Assert.Single(sender.Messages);

        clock.SetUtcNow(now.AddMinutes(1));
        await telegram.RunTickAsync();
        row = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(2, row.DeliveryAttempts);
        AssertClose(clock.UtcNow.AddMinutes(5), row.NextAttemptAt);

        clock.SetUtcNow(clock.UtcNow.AddMinutes(5));
        await telegram.RunTickAsync();
        row = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(3, row.DeliveryAttempts);
        AssertClose(clock.UtcNow.AddMinutes(15), row.NextAttemptAt);

        clock.SetUtcNow(clock.UtcNow.AddMinutes(15));
        await telegram.RunTickAsync();
        row = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(4, row.DeliveryAttempts);
        Assert.Equal(TelegramNotificationDelivery.Pending, row.Delivery);

        clock.SetUtcNow(clock.UtcNow.AddMinutes(15));
        await telegram.RunTickAsync();
        row = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(5, row.DeliveryAttempts);
        Assert.Equal(TelegramNotificationDelivery.Failed, row.Delivery);
        Assert.Null(row.NextAttemptAt);
        Assert.Equal(5, sender.Messages.Count);

        clock.SetUtcNow(clock.UtcNow.AddMinutes(15));
        var exhausted = await telegram.RunTickAsync();

        Assert.Equal(0, exhausted.Failed);
        Assert.Equal(0, exhausted.Sent);
        Assert.Equal(5, sender.Messages.Count);

        var settings = await telegram.FindClientSettingsAsync(customer.Id);
        Assert.NotNull(settings);
        Assert.Equal(ClientChatId, settings.TelegramChatId);
    }

    [Fact(Timeout = 180_000)]
    public async Task Cleanup_DeletesExpiredRowsAndKeepsClientSettings()
    {
        var clock = new MutableTimeProvider();
        var sender = new ScriptedTelegramSender();
        await using var app = await StartAsync(sender, clock, TelegramEnabled(retentionDays: 1));
        var telegram = new TelegramIntegrationTestData(app);
        var customer = await app.CreateUserAsync(CustomerEmail("cleanup"));
        await telegram.SeedClientSettingsAsync(customer.Id, ClientChatId);

        var oldRow = CreateNotification(
            customer.Id,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow.AddDays(3));
        var freshRow = CreateNotification(
            customer.Id,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow.AddDays(3));
        Assert.True(oldRow.MarkSent().IsSuccess);
        Assert.True(freshRow.MarkSent().IsSuccess);
        await telegram.AddNotificationAsync(oldRow);
        await telegram.AddNotificationAsync(freshRow);

        clock.SetUtcNow(clock.UtcNow.AddDays(1));
        await telegram.SetNotificationCreatedAtAsync(oldRow.Id, clock.UtcNow.AddDays(-2));
        await telegram.SetNotificationCreatedAtAsync(freshRow.Id, clock.UtcNow.AddHours(-1));

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(0, result.Sent);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(0, result.Failed);

        var remaining = Assert.Single(await telegram.GetAllNotificationsAsync());
        Assert.Equal(freshRow.Id, remaining.Id);

        var settings = await telegram.FindClientSettingsAsync(customer.Id);
        Assert.NotNull(settings);
        Assert.Equal(ClientChatId, settings.TelegramChatId);
    }

    private async Task<TestApp> StartAsync(
        ITelegramSender sender,
        TimeProvider? clock = null,
        Dictionary<string, string?>? configuration = null)
    {
        var app = await TestApp.StartAsync(
            _database,
            configuration ?? TelegramEnabled(),
            timeProvider: clock,
            telegramSender: sender);

        await new TelegramIntegrationTestData(app).WaitForStartupAsync();

        return app;
    }

    private static TelegramNotification CreateNotification(
        Guid userId,
        SeededBooking booking,
        TelegramNotificationKind kind)
        => CreateNotification(userId, booking.Id, booking.StartAt, kind);

    private static TelegramNotification CreateNotification(
        Guid userId,
        Guid bookingId,
        DateTimeOffset startAt,
        TelegramNotificationKind kind = TelegramNotificationKind.Reminder)
        => TelegramNotification.Create(
            kind,
            userId,
            bookingId,
            startAt,
            "Salon Telegram Retry Barber",
            "Telegram Retry Barber",
            "Haircut Telegram Retry Barber",
            SalonTimeZone).Value;

    private static string CustomerEmail(string scenario)
        => $"telegram-retry-{scenario}-{Guid.NewGuid():N}@barbersearch.test";

    /// <summary>
    /// PostgreSQL хранит <c>timestamptz</c> с точностью до микросекунды, а <see cref="DateTimeOffset"/>
    /// в .NET — до 100 нс: сравниваем момент с допуском в одну миллисекунду.
    /// </summary>
    private static void AssertClose(DateTimeOffset expected, DateTimeOffset? actual)
    {
        Assert.NotNull(actual);
        Assert.InRange(
            actual.Value,
            expected.AddMilliseconds(-1),
            expected.AddMilliseconds(1));
    }

    private static Dictionary<string, string?> TelegramEnabled(int retentionDays = 30)
        => new(StringComparer.Ordinal)
        {
            ["TelegramNotifications__Enabled"] = "true",
            ["TelegramNotifications__IntervalSeconds"] = "3600",
            ["TelegramNotifications__RetentionDays"] = retentionDays.ToString(
                System.Globalization.CultureInfo.InvariantCulture),
            ["Telegram__BotToken"] = "123456:integration-test-token",
            ["Telegram__BotUsername"] = "integration_test_bot",
            ["Telegram__WebhookSecret"] = "integration-webhook-secret"
        };
}
