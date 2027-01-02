using BarberSearch.Application.Notifications;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.TelegramNotifications;
using BarberSearch.Domain.Users;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Telegram-напоминания клиенту на реальной PostgreSQL: окно «через час», подтверждённая
/// бронь, привязанный чат, дедупликация, опоздание тика и выключенный флаг канала.
/// </summary>
/// <remarks>
/// Бронь создаётся доменной фабрикой, а <c>created_at</c> сдвигается точечным <c>UPDATE</c>:
/// иначе правило «бронь создана не позже <c>start_at − 60 минут</c>» отсчитывалось бы от
/// текущей секунды. Тик воркера вызывается явно, стартовый тик — через helper.
/// </remarks>
[Collection(IntegrationCollection.Name)]
public sealed class TelegramReminderTests
{
    private const string CustomerFirstName = "Пётр";
    private const string CustomerLastName = "Секретов";
    private const string CustomerPhone = "+7 999 000-11-22";
    private const string CustomerNote = "Секретная заметка клиента";
    private const long ChatId = 811_000;

    private readonly PostgresFixture _database;

    public TelegramReminderTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task ConfirmedBooking_InsideTheWindow_CreatesAndDeliversTheReminder()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var telegram = new TelegramIntegrationTestData(app);

        var customer = await SeedBookingAsync(app, "Telegram Reminder Barber");

        var result = await telegram.RunTickAsync();

        Assert.Equal(1, result.Created);
        Assert.Equal(1, result.Sent);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(0, result.Failed);

        var row = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(TelegramNotificationKind.Reminder, row.Kind);
        Assert.Equal(customer.Id, row.UserId);
        Assert.Equal(TelegramNotificationDelivery.Sent, row.Delivery);
        Assert.Equal("Salon Telegram Reminder Barber", row.SalonName);
        Assert.Equal("Telegram Reminder Barber", row.BarberName);
        Assert.Equal("Haircut Telegram Reminder Barber", row.ServiceName);
        Assert.Equal("Europe/Berlin", row.SalonTimeZoneId);

        var message = Assert.Single(sender.Messages);
        Assert.Equal(ChatId, message.ChatId);
        Assert.StartsWith(
            "Через час: салон «Salon Telegram Reminder Barber»\n",
            message.Text,
            StringComparison.Ordinal);
        Assert.StartsWith(
            "Мастер Telegram Reminder Barber · Haircut Telegram Reminder Barber · ",
            message.Text.Split('\n')[1],
            StringComparison.Ordinal);
        Assert.EndsWith(
            "\nОткрыть кабинет: /account",
            message.Text,
            StringComparison.Ordinal);
        Assert.DoesNotContain(CustomerFirstName, message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(CustomerLastName, message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(CustomerPhone, message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(CustomerNote, message.Text, StringComparison.Ordinal);
    }

    [Fact(Timeout = 180_000)]
    public async Task TwoParallelTicks_CreateExactlyOneReminder()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var telegram = new TelegramIntegrationTestData(app);

        var customer = await SeedBookingAsync(app, "Telegram Parallel Reminder Barber");

        var results = await Task.WhenAll(
            telegram.RunTickAsync(),
            telegram.RunTickAsync());

        Assert.Equal(1, results.Sum(result => result.Created));
        Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Single(sender.Messages);
    }

    [Fact(Timeout = 180_000)]
    public async Task BookingCreatedInsideTheWindow_IsNotReminded()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var telegram = new TelegramIntegrationTestData(app);

        var customer = await SeedBookingAsync(
            app,
            "Telegram Window Reminder Barber",
            shiftCreatedAt: false);

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Empty(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Empty(sender.Messages);
    }

    [Fact(Timeout = 180_000)]
    public async Task BookingBeyondTheWindow_IsNotReminded()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var telegram = new TelegramIntegrationTestData(app);

        var customer = await SeedBookingAsync(
            app,
            "Telegram Beyond Reminder Barber",
            startAt: DateTimeOffset.UtcNow.AddMinutes(61));

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Empty(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Empty(sender.Messages);
    }

    [Fact(Timeout = 180_000)]
    public async Task BookingTooLateForTheTick_IsSkipped()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var telegram = new TelegramIntegrationTestData(app);

        // Интервал тика 3600 с даёт допуск 5 минут: 54 минуты до визита — уже поздно.
        var customer = await SeedBookingAsync(
            app,
            "Telegram Late Reminder Barber",
            startAt: DateTimeOffset.UtcNow.AddMinutes(54));

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Empty(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Empty(sender.Messages);
    }

    [Fact(Timeout = 180_000)]
    public async Task PendingBooking_IsNotReminded()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var telegram = new TelegramIntegrationTestData(app);

        var customer = await SeedBookingAsync(
            app,
            "Telegram Pending Reminder Barber",
            status: BookingStatus.Pending);

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Empty(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Empty(sender.Messages);
    }

    [Fact(Timeout = 180_000)]
    public async Task RepeatedTick_DeduplicatesTheReminder()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var telegram = new TelegramIntegrationTestData(app);

        var customer = await SeedBookingAsync(app, "Telegram Dedup Reminder Barber");

        var first = await telegram.RunTickAsync();
        var second = await telegram.RunTickAsync();

        Assert.Equal(1, first.Created);
        Assert.Equal(0, second.Created);
        Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Single(sender.Messages);
    }

    [Fact(Timeout = 180_000)]
    public async Task WithoutLinkedChat_NoReminderIsCreated()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var telegram = new TelegramIntegrationTestData(app);

        await SeedBookingAsync(
            app,
            "Telegram No Chat Reminder Barber",
            seedChat: false);

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(0, result.Sent);
        Assert.Empty(await telegram.GetAllNotificationsAsync());
        Assert.Empty(sender.Messages);
    }

    [Fact(Timeout = 180_000)]
    public async Task DisabledWorker_CreatesNoRows()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender, TelegramDisabled());
        var telegram = new TelegramIntegrationTestData(app);

        var customer = await SeedBookingAsync(app, "Telegram Disabled Reminder Barber");

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(0, result.Sent);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(0, result.Failed);
        Assert.Empty(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Empty(sender.Messages);
    }

    /// <summary>
    /// Создаёт подтверждённую (или заданную) бронь, сдвигает <c>created_at</c> в прошлое и
    /// привязывает клиентский чат.
    /// </summary>
    private static async Task<User> SeedBookingAsync(
        TestApp app,
        string barberName,
        DateTimeOffset? startAt = null,
        BookingStatus status = BookingStatus.Confirmed,
        bool seedChat = true,
        bool shiftCreatedAt = true)
    {
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);
        var barber = await data.CreateBookableBarberAsync(barberName);
        var customer = await app.CreateUserAsync(
            $"telegram-reminder-{Guid.NewGuid():N}@barbersearch.test");

        await notifications.SetCustomerProfileAsync(
            customer.Id,
            CustomerFirstName,
            CustomerLastName,
            CustomerPhone);

        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            startAt ?? DateTimeOffset.UtcNow.AddMinutes(59),
            status,
            customerNote: CustomerNote);

        if (shiftCreatedAt)
        {
            await data.SetBookingCreatedAtAsync(
                booking.Id,
                DateTimeOffset.UtcNow.AddHours(-2));
        }

        if (seedChat)
        {
            await telegram.SeedClientSettingsAsync(customer.Id, ChatId);
        }

        return customer;
    }

    private async Task<TestApp> StartTelegramAsync(
        ITelegramSender sender,
        Dictionary<string, string?>? configuration = null)
    {
        var app = await TestApp.StartAsync(
            _database,
            configuration ?? TelegramEnabled(),
            telegramSender: sender);

        await new TelegramIntegrationTestData(app).WaitForStartupAsync();

        return app;
    }

    private static Dictionary<string, string?> TelegramEnabled()
        => new(StringComparer.Ordinal)
        {
            ["TelegramNotifications__Enabled"] = "true",
            ["TelegramNotifications__IntervalSeconds"] = "3600",
            ["Telegram__BotToken"] = "123456:integration-test-token",
            ["Telegram__BotUsername"] = "integration_test_bot",
            ["Telegram__WebhookSecret"] = "integration-webhook-secret"
        };

    private static Dictionary<string, string?> TelegramDisabled()
        => new(StringComparer.Ordinal)
        {
            ["TelegramNotifications__Enabled"] = "false",
            ["Telegram__BotToken"] = "123456:integration-test-token",
            ["Telegram__BotUsername"] = "integration_test_bot",
            ["Telegram__WebhookSecret"] = "integration-webhook-secret"
        };
}
