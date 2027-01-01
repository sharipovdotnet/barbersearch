using BarberSearch.Application.Push;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Application.TelegramNotifications.CreateDueTelegramNotifications;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Domain.TelegramNotifications;
using Microsoft.Extensions.Logging.Abstractions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Тик создания Telegram-напоминаний: окно «через час», только подтверждённая бронь
/// зарегистрированного клиента с привязанным чатом, дедупликация и опоздание тика.
/// </summary>
public class TelegramNotificationCreationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid UserId = Guid.CreateVersion7();

    private const int LeadMinutes = TelegramNotificationsOptions.REMINDER_LEAD_MINUTES;

    private const string SalonTimeZone = "Asia/Yekaterinburg";

    [Fact]
    public async Task Tick_WithBookingInsideWindow_CreatesTheSnapshot()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(59);
        var booking = CreateBooking(startAt);
        context.Source.AddBooking(booking);

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Created);
        Assert.Equal(0, result.Value.SkippedLate);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.Reminder, notification.Kind);
        Assert.Equal(UserId, notification.UserId);
        Assert.Equal(booking.BookingId, notification.BookingId);
        Assert.Equal(startAt, notification.StartAt);
        Assert.Equal("Барбершоп", notification.SalonName);
        Assert.Equal("Иван", notification.BarberName);
        Assert.Equal("Стрижка", notification.ServiceName);
        Assert.Equal(SalonTimeZone, notification.SalonTimeZoneId);
        Assert.Equal(TelegramNotificationDelivery.Pending, notification.Delivery);
        Assert.Equal(1, context.Notifications.AddCalls);
    }

    [Fact]
    public async Task Tick_WithBookingExactlyAtTheLeadBoundary_Creates()
    {
        var context = CreateContext();
        context.Source.AddBooking(CreateBooking(Now.AddMinutes(LeadMinutes)));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Created);
    }

    [Fact]
    public async Task Tick_WithBookingOneSecondBeyondTheWindow_DoesNotCreate()
    {
        var context = CreateContext();
        context.Source.AddBooking(CreateBooking(Now.AddMinutes(LeadMinutes).AddSeconds(1)));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Created);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Tick_WithBookingStartingNow_DoesNotCreate()
    {
        var context = CreateContext();
        context.Source.AddBooking(CreateBooking(Now));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Created);
    }

    [Fact]
    public async Task Tick_WithUnconfirmedBooking_DoesNotCreate()
    {
        var context = CreateContext();
        context.Source.AddBooking(CreateBooking(Now.AddMinutes(30)), isConfirmed: false);

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Created);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Tick_WithGuestBooking_DoesNotCreate()
    {
        var context = CreateContext();
        context.Source.AddGuestBooking(
            Guid.CreateVersion7(),
            Now.AddMinutes(30),
            Now.AddHours(-2));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Created);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Tick_WithBookingCreatedInsideTheWindow_DoesNotCreate()
    {
        var context = CreateContext();
        context.Source.AddBooking(CreateBooking(
            Now.AddMinutes(59),
            createdAt: Now.AddSeconds(-30)));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Created);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Tick_Repeated_CreatesOnlyOneRow()
    {
        var context = CreateContext();
        context.Source.AddBooking(CreateBooking(Now.AddMinutes(59)));

        var first = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);
        var second = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.Equal(1, first.Value.Created);
        Assert.Equal(0, second.Value.Created);
        Assert.Single(context.Notifications.Items);
        Assert.Equal(2, context.Notifications.AddCalls);
    }

    [Fact]
    public async Task Tick_WithBookingInsideWindowButTooLate_SkipsAndCounts()
    {
        // 55 минут до визита при окне 60 и интервале 60: разница больше двух тиков (120 с).
        var context = CreateContext();
        context.Source.AddBooking(CreateBooking(Now.AddMinutes(55)));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Created);
        Assert.Equal(1, result.Value.SkippedLate);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Tick_WithBookingExactlyAtLateToleranceBoundary_Creates()
    {
        // 60 минут окна минус допуск 2 * 60 секунд: ровно на границе ещё создаём.
        var context = CreateContext();
        context.Source.AddBooking(CreateBooking(Now.AddMinutes(60).AddSeconds(-120)));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Created);
        Assert.Equal(0, result.Value.SkippedLate);
    }

    [Fact]
    public async Task Tick_OneSecondBeyondLateTolerance_Skips()
    {
        var context = CreateContext();
        context.Source.AddBooking(CreateBooking(Now.AddMinutes(60).AddSeconds(-121)));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Created);
        Assert.Equal(1, result.Value.SkippedLate);
    }

    [Fact]
    public async Task Tick_WithLongInterval_UsesTheFiveMinuteLateTolerance()
    {
        // Интервал 3600 с даёт допуск 2 * 3600, ограниченный пятью минутами: 55 минут — не поздно.
        var context = CreateContext(intervalSeconds: 3600);
        context.Source.AddBooking(CreateBooking(Now.AddMinutes(55)));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Created);
        Assert.Equal(0, result.Value.SkippedLate);
    }

    [Fact]
    public async Task Tick_WhenClientChatIsNotLinked_DoesNotCreate()
    {
        var context = CreateContext(linked: false);
        context.Source.AddBooking(CreateBooking(Now.AddMinutes(59)));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Created);
        Assert.Empty(context.Notifications.Items);
        Assert.Equal(0, context.Notifications.AddCalls);
    }

    [Fact]
    public async Task Tick_WhenClientSettingsExistButChatIsNotLinked_DoesNotCreate()
    {
        var context = CreateContext(linked: false);
        context.ClientSettings.Seed(
            ClientTelegramSettings.CreateDefault(UserId).Value);
        context.Source.AddBooking(CreateBooking(Now.AddMinutes(59)));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Created);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Tick_WhenChannelDisabled_DoesNotReadOrCreate()
    {
        var context = CreateContext(enabled: false);
        context.Source.AddBooking(CreateBooking(Now.AddMinutes(59)));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Created);
        Assert.Equal(0, result.Value.SkippedLate);
        Assert.Equal(0, context.Source.GetDueCalls);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Tick_WhenBotIsNotConfigured_DoesNotCreate()
    {
        var context = CreateContext(botConfigured: false);
        context.Source.AddBooking(CreateBooking(Now.AddMinutes(59)));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Created);
        Assert.Equal(0, context.Source.GetDueCalls);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Tick_WithRepositoryFailure_ReturnsFailureAndStops()
    {
        var context = CreateContext();
        context.Source.AddBooking(CreateBooking(Now.AddMinutes(59)));
        context.Notifications.OnAdd = _ => new Failure(
            Error.Failure("internal.database", "The Telegram notification could not be saved."));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("internal.database", result.Error.Errors[0].Code);
    }

    [Fact]
    public async Task Tick_WithSettingsLookupFailure_ReturnsFailure()
    {
        var context = CreateContext();
        context.Source.AddBooking(CreateBooking(Now.AddMinutes(59)));
        context.ClientSettings.FindFailure = new Failure(
            Error.Failure("internal.database", "The client settings could not be read."));

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("internal.database", result.Error.Errors[0].Code);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Tick_WithInvalidSnapshotSkipsThatBookingAndContinues()
    {
        var context = CreateContext();
        var invalid = CreateBooking(Now.AddMinutes(59), serviceName: new string('v', 201));
        var valid = CreateBooking(Now.AddMinutes(58));
        context.Source.AddBooking(invalid);
        context.Source.AddBooking(valid);

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Created);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(valid.BookingId, notification.BookingId);
    }

    [Fact]
    public async Task Tick_WhenTheSameReminderAlreadyExists_DoesNotCreateASecondRow()
    {
        var context = CreateContext();
        var booking = CreateBooking(Now.AddMinutes(59));
        context.Source.AddBooking(booking);
        context.Notifications.Seed(TelegramNotification.Create(
            TelegramNotificationKind.Reminder,
            UserId,
            booking.BookingId,
            booking.StartAt,
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone).Value);

        var result = await context.Handler.Handle(
            new CreateDueTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Created);
        Assert.Single(context.Notifications.Items);
        Assert.Equal(1, context.Notifications.AddCalls);
    }

    private static PushReminderBooking CreateBooking(
        DateTimeOffset startAt,
        DateTimeOffset? createdAt = null,
        string? serviceName = "Стрижка")
        => new(
            Guid.CreateVersion7(),
            UserId,
            startAt,
            serviceName,
            "Барбершоп",
            "Иван",
            SalonTimeZone,
            createdAt ?? startAt.AddMinutes(-LeadMinutes));

    private static Context CreateContext(
        bool enabled = true,
        bool botConfigured = true,
        bool linked = true,
        int intervalSeconds = 60)
    {
        var notifications = new FakeTelegramNotificationRepository();
        var source = new FakePushSourceRepository();
        var clientSettings = new FakeClientTelegramSettingsRepository();
        var clock = new FakeTimeProvider(Now);

        if (linked)
        {
            var settings = ClientTelegramSettings.CreateDefault(UserId).Value;
            Assert.True(settings.LinkTelegram(4242, Now).IsSuccess);
            clientSettings.Seed(settings);
        }

        var options = new TelegramNotificationsOptions
        {
            Enabled = enabled,
            IntervalSeconds = intervalSeconds,
            MaxAttempts = 5
        };

        var handler = new CreateDueTelegramNotificationsHandler(
            notifications,
            clientSettings,
            source,
            options,
            new FakeTelegramBot(isConfigured: botConfigured),
            clock,
            NullLogger<CreateDueTelegramNotificationsHandler>.Instance);

        return new Context(handler, notifications, source, clientSettings);
    }

    private sealed record Context(
        CreateDueTelegramNotificationsHandler Handler,
        FakeTelegramNotificationRepository Notifications,
        FakePushSourceRepository Source,
        FakeClientTelegramSettingsRepository ClientSettings);
}
