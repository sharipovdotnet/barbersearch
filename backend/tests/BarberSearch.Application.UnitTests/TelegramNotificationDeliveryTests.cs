using System.Globalization;
using BarberSearch.Application.Notifications;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Application.TelegramNotifications.CleanupTelegramNotifications;
using BarberSearch.Application.TelegramNotifications.DeliverPendingTelegramNotifications;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Notifications;
using BarberSearch.Domain.TelegramNotifications;
using Microsoft.Extensions.Logging.Abstractions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Тик доставки Telegram-уведомлений: успех, все причины пропуска, отсутствие чата и его
/// отвязка при 400/403, временные ошибки с расписанием 1/5/15 минут и бюджетом попыток.
/// </summary>
/// <remarks>
/// Текст проверяется байт в байт только в успешных сценариях: остальные тесты проверяют
/// переходы доставки, счётчики и отсутствие ПДн в <c>LastError</c> и журнале.
/// </remarks>
public class TelegramNotificationDeliveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid CustomerId = Guid.CreateVersion7();

    private static readonly Guid OwnerId = Guid.CreateVersion7();

    private const long ClientChatId = 987_654_321_987;

    private const long BarberChatId = 555_000_111_222;

    private const string PublicUrl = "https://barber.example";

    private const string SalonTimeZone = "Asia/Yekaterinburg";

    [Fact]
    public async Task Deliver_ClientReminder_SendsTheExactTextAndMarksSent()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(30);
        var booking = AddBooking(context, CustomerId, startAt, BookingStatus.Confirmed);
        var notification = CreateNotification(CustomerId, booking.Id, startAt);
        context.Notifications.Seed(notification);

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);
        Assert.Equal(0, result.Value.Skipped);
        Assert.Equal(0, result.Value.Failed);
        Assert.Equal(TelegramNotificationDelivery.Sent, notification.Delivery);
        Assert.Equal(1, context.Notifications.UpdateCalls);
        Assert.Equal(Now, context.Notifications.LastPendingNow);

        var call = Assert.Single(context.Telegram.Calls);
        Assert.Equal(ClientChatId, call.ChatId);
        Assert.Equal(
            "Через час: салон «Барбершоп»\n"
            + "Мастер Иван · Стрижка · сегодня в 17:30\n"
            + "Открыть кабинет: https://barber.example/account",
            call.Text);
    }

    [Fact]
    public async Task Deliver_BarberEvent_UsesBarberChatAndBarberLink()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(30);
        var booking = AddBooking(context, CustomerId, startAt, BookingStatus.Pending);
        var notification = CreateNotification(
            OwnerId,
            booking.Id,
            startAt,
            TelegramNotificationKind.BarberBookingCreated);
        context.Notifications.Seed(notification);

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);

        var call = Assert.Single(context.Telegram.Calls);
        Assert.Equal(BarberChatId, call.ChatId);
        Assert.Equal(
            "Новая запись\n"
            + "Стрижка · сегодня в 17:30 · салон «Барбершоп»\n"
            + "Открыть кабинет: https://barber.example/barber",
            call.Text);
        Assert.Equal(TelegramNotificationDelivery.Sent, notification.Delivery);
    }

    [Fact]
    public async Task Deliver_PendingSelfBooking_IsDelivered()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(30);
        var booking = AddBooking(context, CustomerId, startAt, BookingStatus.Pending);
        var notification = CreateNotification(
            CustomerId,
            booking.Id,
            startAt,
            TelegramNotificationKind.BookingCreatedByCustomer);
        context.Notifications.Seed(notification);

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);
        Assert.Equal(0, result.Value.Skipped);

        var call = Assert.Single(context.Telegram.Calls);
        Assert.StartsWith(
            "Вы записались: салон «Барбершоп»\n",
            call.Text,
            StringComparison.Ordinal);
        Assert.Equal(TelegramNotificationDelivery.Sent, notification.Delivery);
    }

    [Fact]
    public async Task Deliver_WhenClientChatIsNotLinked_SkipsWithNotLinkedReason()
    {
        var context = CreateContext(clientLinked: false);
        var startAt = Now.AddMinutes(30);
        var booking = AddBooking(context, CustomerId, startAt, BookingStatus.Confirmed);
        var notification = CreateNotification(CustomerId, booking.Id, startAt);
        context.Notifications.Seed(notification);

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Sent);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal(TelegramNotificationDelivery.Skipped, notification.Delivery);
        Assert.Equal("telegram is not linked", notification.LastError);
        Assert.Empty(context.Telegram.Calls);
    }

    [Fact]
    public async Task Deliver_BarberEvent_WhenOnlyClientChatIsLinked_Skips()
    {
        // Получатель мастерского вида берётся из barber_notification_settings, а не из
        // клиентской таблицы: привязанный клиентский чат не должен получать «Новую запись».
        var context = CreateContext(clientLinked: true, barberLinked: false);
        var startAt = Now.AddMinutes(30);
        var booking = AddBooking(context, CustomerId, startAt, BookingStatus.Pending);
        var notification = CreateNotification(
            OwnerId,
            booking.Id,
            startAt,
            TelegramNotificationKind.BarberBookingCreated);
        context.Notifications.Seed(notification);

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Sent);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("telegram is not linked", notification.LastError);
        Assert.Empty(context.Telegram.Calls);
    }

    [Fact]
    public async Task Deliver_WhenChatWasUnlinkedAfterEnqueue_SkipsWithNotLinkedReason()
    {
        var context = CreateContext();
        Assert.True(context.ClientSettings.All.Single().UnlinkTelegram().IsSuccess);
        var startAt = Now.AddMinutes(30);
        var booking = AddBooking(context, CustomerId, startAt, BookingStatus.Confirmed);
        var notification = CreateNotification(CustomerId, booking.Id, startAt);
        context.Notifications.Seed(notification);

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("telegram is not linked", notification.LastError);
        Assert.Empty(context.Telegram.Calls);
    }

    [Fact]
    public async Task Deliver_WhenChatIsUnavailable_SkipsAndUnlinksTheClientChat()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(30);
        var booking = AddBooking(context, CustomerId, startAt, BookingStatus.Confirmed);
        var notification = CreateNotification(CustomerId, booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Telegram.Result = FakeTelegramSender.ChatUnavailable();

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Sent);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal(0, result.Value.Failed);
        Assert.Equal(TelegramNotificationDelivery.Skipped, notification.Delivery);
        Assert.Equal("telegram chat is unavailable", notification.LastError);
        Assert.Equal(0, notification.DeliveryAttempts);
        Assert.Single(context.Telegram.Calls);

        var settings = Assert.Single(context.ClientSettings.All);
        Assert.Null(settings.TelegramChatId);
        Assert.False(settings.IsTelegramLinked);
        Assert.Equal(1, context.ClientSettings.UpdateCalls);

        var chatId = ClientChatId.ToString(CultureInfo.InvariantCulture);
        Assert.DoesNotContain(chatId, string.Join("\n", context.Logger.Messages), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deliver_WhenChatIsUnavailable_ForBarberEvent_UnlinksTheBarberChat()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(30);
        var booking = AddBooking(context, CustomerId, startAt, BookingStatus.Pending);
        var notification = CreateNotification(
            OwnerId,
            booking.Id,
            startAt,
            TelegramNotificationKind.BarberBookingCreated);
        context.Notifications.Seed(notification);
        context.Telegram.Result = FakeTelegramSender.ChatUnavailable();

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("telegram chat is unavailable", notification.LastError);

        var barberSettings = Assert.Single(context.BarberSettings.All);
        Assert.Null(barberSettings.TelegramChatId);
        Assert.False(barberSettings.IsTelegramLinked);

        var clientSettings = Assert.Single(context.ClientSettings.All);
        Assert.Equal(ClientChatId, clientSettings.TelegramChatId);
    }

    [Fact]
    public async Task Deliver_WithTemporaryFailure_RetriesWithBackoffAndFailsAfterFiveAttempts()
    {
        var context = CreateContext();
        var startAt = Now.AddHours(2);
        var booking = AddBooking(context, CustomerId, startAt, BookingStatus.Confirmed);
        var notification = CreateNotification(CustomerId, booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Telegram.Result = FakeTelegramSender.TemporaryFailure();

        var first = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.Equal(1, first.Value.Failed);
        Assert.Equal(TelegramNotificationDelivery.Pending, notification.Delivery);
        Assert.Equal(1, notification.DeliveryAttempts);
        Assert.Equal(Now.AddMinutes(1), notification.NextAttemptAt);
        Assert.Equal("notification.telegram.send", notification.LastError);

        context.Clock.UtcNow = Now.AddMinutes(1);
        await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.Equal(2, notification.DeliveryAttempts);
        Assert.Equal(context.Clock.UtcNow.AddMinutes(5), notification.NextAttemptAt);

        context.Clock.UtcNow = context.Clock.UtcNow.AddMinutes(5);
        await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.Equal(3, notification.DeliveryAttempts);
        Assert.Equal(context.Clock.UtcNow.AddMinutes(15), notification.NextAttemptAt);

        context.Clock.UtcNow = context.Clock.UtcNow.AddMinutes(15);
        await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.Equal(4, notification.DeliveryAttempts);
        Assert.Equal(TelegramNotificationDelivery.Pending, notification.Delivery);

        context.Clock.UtcNow = context.Clock.UtcNow.AddMinutes(15);
        var fifth = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.Equal(1, fifth.Value.Failed);
        Assert.Equal(5, notification.DeliveryAttempts);
        Assert.Equal(TelegramNotificationDelivery.Failed, notification.Delivery);
        Assert.Null(notification.NextAttemptAt);

        // Шестая попытка не берётся в пачку: исчерпанный лимит — терминальное состояние.
        context.Clock.UtcNow = context.Clock.UtcNow.AddMinutes(15);
        var exhausted = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.Equal(0, exhausted.Value.Failed);
        Assert.Equal(0, exhausted.Value.Sent);
        Assert.Equal(0, exhausted.Value.Skipped);
        Assert.Equal(5, context.Telegram.Calls.Count);

        var settings = Assert.Single(context.ClientSettings.All);
        Assert.True(settings.IsTelegramLinked);
    }

    [Fact]
    public async Task Deliver_WithConfiguredMaxAttempts_FailsEarlier()
    {
        var context = CreateContext(maxAttempts: 2);
        var startAt = Now.AddHours(2);
        var booking = AddBooking(context, CustomerId, startAt, BookingStatus.Confirmed);
        var notification = CreateNotification(CustomerId, booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Telegram.Result = FakeTelegramSender.TemporaryFailure();

        await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);
        Assert.Equal(TelegramNotificationDelivery.Pending, notification.Delivery);

        context.Clock.UtcNow = Now.AddMinutes(1);
        await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.Equal(TelegramNotificationDelivery.Failed, notification.Delivery);
        Assert.Equal(2, notification.DeliveryAttempts);
        Assert.Null(notification.NextAttemptAt);
        Assert.Equal(2, context.Telegram.Calls.Count);
    }

    [Fact]
    public async Task Deliver_DoesNotStoreTheProviderMessageOrPersonalDataInLastError()
    {
        var context = CreateContext();
        var startAt = Now.AddHours(2);
        var booking = AddBooking(context, CustomerId, startAt, BookingStatus.Confirmed);
        var notification = CreateNotification(CustomerId, booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Telegram.Result = new Failure(Error.Failure(
            ApiErrorCodes.Notification.TelegramSendFailed,
            "Telegram send failed for chat 987654321987, customer Анна Петрова +79990000000"));

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Failed);
        Assert.Equal("notification.telegram.send", notification.LastError);
        Assert.DoesNotContain("987654321987", notification.LastError, StringComparison.Ordinal);
        Assert.DoesNotContain("Анна", notification.LastError, StringComparison.Ordinal);
        Assert.DoesNotContain("+79990000000", notification.LastError, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Deliver_WhenChannelDisabledOrBotNotConfigured_DoesNothing(
        bool enabled,
        bool botConfigured)
    {
        var context = CreateContext(enabled: enabled, botConfigured: botConfigured);
        var startAt = Now.AddMinutes(30);
        var booking = AddBooking(context, CustomerId, startAt, BookingStatus.Confirmed);
        var notification = CreateNotification(CustomerId, booking.Id, startAt);
        context.Notifications.Seed(notification);

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Sent);
        Assert.Equal(0, result.Value.Skipped);
        Assert.Equal(0, result.Value.Failed);
        Assert.Equal(0, context.Notifications.PendingCalls);
        Assert.Equal(0, context.Notifications.UpdateCalls);
        Assert.Equal(TelegramNotificationDelivery.Pending, notification.Delivery);
        Assert.Empty(context.Telegram.Calls);
    }

    [Fact]
    public async Task Deliver_UsesTheConfiguredBatchSize()
    {
        var context = CreateContext(batchSize: 1);
        var startAt = Now.AddMinutes(30);
        var firstBooking = AddBooking(context, CustomerId, startAt, BookingStatus.Confirmed);
        var secondBooking = AddBooking(context, CustomerId, startAt, BookingStatus.Confirmed);
        var first = CreateNotification(CustomerId, firstBooking.Id, startAt);
        var second = CreateNotification(CustomerId, secondBooking.Id, startAt);
        context.Notifications.Seed(first);
        context.Notifications.Seed(second);

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);
        Assert.Equal(1, context.Notifications.PendingCalls);
        Assert.Equal(1, context.Notifications.LastBatchSize);
        Assert.Single(context.Telegram.Calls);
        Assert.Equal(1, new[] { first, second }.Count(row =>
            row.Delivery == TelegramNotificationDelivery.Pending));
    }

    [Theory]
    [InlineData(TelegramNotificationKind.Reminder, BookingStatus.Cancelled, "booking is not confirmed")]
    [InlineData(TelegramNotificationKind.Reminder, BookingStatus.Pending, "booking is not confirmed")]
    [InlineData(TelegramNotificationKind.BookingConfirmed, BookingStatus.Pending, "booking is not confirmed")]
    [InlineData(TelegramNotificationKind.BookingConfirmed, BookingStatus.Cancelled, "booking is not confirmed")]
    [InlineData(TelegramNotificationKind.BookingCancelledByCustomer, BookingStatus.Confirmed, "booking is not cancelled")]
    [InlineData(TelegramNotificationKind.BookingCancelledByBarber, BookingStatus.Confirmed, "booking is not cancelled")]
    [InlineData(TelegramNotificationKind.BarberBookingCancelled, BookingStatus.Confirmed, "booking is not cancelled")]
    [InlineData(TelegramNotificationKind.BookingCreatedByCustomer, BookingStatus.Cancelled, "booking is cancelled")]
    [InlineData(TelegramNotificationKind.BookingCreatedByBarber, BookingStatus.Cancelled, "booking is cancelled")]
    [InlineData(TelegramNotificationKind.BarberBookingCreated, BookingStatus.Cancelled, "booking is cancelled")]
    [InlineData(TelegramNotificationKind.BookingRescheduledByBarber, BookingStatus.Cancelled, "booking is not active")]
    [InlineData(TelegramNotificationKind.BookingRescheduledByCustomer, BookingStatus.Completed, "booking is not active")]
    [InlineData(TelegramNotificationKind.BookingRescheduledByBarber, BookingStatus.NoShow, "booking is not active")]
    [InlineData(TelegramNotificationKind.BookingRescheduledByCustomer, BookingStatus.Cancelled, "booking is not active")]
    public async Task Deliver_WhenTheBookingNoLongerMatchesTheEvent_SkipsWithTheSharedReason(
        TelegramNotificationKind kind,
        BookingStatus status,
        string expectedReason)
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(30);
        var booking = AddBooking(context, CustomerId, startAt, status);
        var recipient = BookingNotificationPolicy.IsBarberKind(kind) ? OwnerId : CustomerId;
        var notification = CreateNotification(recipient, booking.Id, startAt, kind);
        context.Notifications.Seed(notification);

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Sent);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal(TelegramNotificationDelivery.Skipped, notification.Delivery);
        Assert.Equal(expectedReason, notification.LastError);
        Assert.Empty(context.Telegram.Calls);
    }

    [Fact]
    public async Task Deliver_WhenBookingIsMissing_SkipsAsDeleted()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(30);
        var notification = CreateNotification(
            CustomerId,
            Guid.CreateVersion7(),
            startAt,
            TelegramNotificationKind.BookingCreatedByCustomer);
        context.Notifications.Seed(notification);

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking was deleted", notification.LastError);
        Assert.Empty(context.Telegram.Calls);
    }

    [Fact]
    public async Task Deliver_WhenBookingWasRescheduled_SkipsAsRescheduled()
    {
        var context = CreateContext();
        var notificationStart = Now.AddMinutes(30);
        var booking = AddBooking(
            context,
            CustomerId,
            notificationStart.AddMinutes(10),
            BookingStatus.Confirmed);
        var notification = CreateNotification(CustomerId, booking.Id, notificationStart);
        context.Notifications.Seed(notification);

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking was rescheduled", notification.LastError);
        Assert.Empty(context.Telegram.Calls);
    }

    [Fact]
    public async Task Deliver_WhenTheWindowIsClosed_Skips()
    {
        var context = CreateContext();
        var booking = AddBooking(context, CustomerId, Now, BookingStatus.Confirmed);
        var notification = CreateNotification(CustomerId, booking.Id, Now);
        context.Notifications.Seed(notification);

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("window closed", notification.LastError);
        Assert.Empty(context.Telegram.Calls);
    }

    [Fact]
    public async Task Deliver_WhenPendingLookupFails_ReturnsFailure()
    {
        var context = CreateContext();
        context.Notifications.PendingFailure = new Failure(
            Error.Failure("internal.database", "The queue could not be read."));

        var result = await context.Handler.Handle(
            new DeliverPendingTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("internal.database", result.Error.Errors[0].Code);
        Assert.Empty(context.Telegram.Calls);
    }

    [Fact]
    public async Task Cleanup_DeletesRowsOlderThanTheCutoffFromTheClock()
    {
        var notifications = new FakeTelegramNotificationRepository();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(31));
        var handler = new CleanupTelegramNotificationsHandler(
            notifications,
            new TelegramNotificationsOptions { RetentionDays = 30 },
            clock);
        notifications.Seed(TelegramNotification.Create(
            TelegramNotificationKind.Reminder,
            CustomerId,
            Guid.CreateVersion7(),
            Now,
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone).Value);

        var result = await handler.Handle(
            new CleanupTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Deleted);
        Assert.Empty(notifications.Items);
        Assert.Equal(clock.UtcNow.AddDays(-30), notifications.LastDeleteCutoff);
    }

    [Fact]
    public async Task Cleanup_WithNonPositiveRetention_UsesTheDefault()
    {
        var notifications = new FakeTelegramNotificationRepository();
        var clock = new FakeTimeProvider(Now);
        var handler = new CleanupTelegramNotificationsHandler(
            notifications,
            new TelegramNotificationsOptions { RetentionDays = 0 },
            clock);

        var result = await handler.Handle(
            new CleanupTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Deleted);
        Assert.Equal(
            Now.AddDays(-TelegramNotificationsOptions.DEFAULT_RETENTION_DAYS),
            notifications.LastDeleteCutoff);
    }

    [Fact]
    public async Task Cleanup_WhenTheRepositoryFails_ReturnsFailure()
    {
        var notifications = new FakeTelegramNotificationRepository
        {
            DeleteFailure = new Failure(
                Error.Failure("internal.database", "The cleanup failed."))
        };
        var handler = new CleanupTelegramNotificationsHandler(
            notifications,
            new TelegramNotificationsOptions { RetentionDays = 30 },
            new FakeTimeProvider(Now));

        var result = await handler.Handle(
            new CleanupTelegramNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("internal.database", result.Error.Errors[0].Code);
    }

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
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone).Value;

    private static Booking AddBooking(
        Context context,
        Guid userId,
        DateTimeOffset startAt,
        BookingStatus status)
    {
        var booking = Booking.Create(
            userId,
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            startAt,
            startAt.AddMinutes(30),
            1500m,
            $"key-{Guid.NewGuid()}").Value;

        switch (status)
        {
            case BookingStatus.Pending:
                break;
            case BookingStatus.Confirmed:
                Assert.True(booking.Confirm().IsSuccess);
                break;
            case BookingStatus.Cancelled:
                Assert.True(booking.Cancel().IsSuccess);
                break;
            case BookingStatus.Completed:
                Assert.True(booking.Confirm().IsSuccess);
                Assert.True(booking.Complete().IsSuccess);
                break;
            case BookingStatus.NoShow:
                Assert.True(booking.Confirm().IsSuccess);
                Assert.True(booking.MarkNoShow().IsSuccess);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(status), status, "Unsupported status.");
        }

        context.Bookings.Add(booking);

        return booking;
    }

    private static Context CreateContext(
        bool enabled = true,
        bool botConfigured = true,
        bool clientLinked = true,
        bool barberLinked = true,
        int maxAttempts = 5,
        int batchSize = 20)
    {
        var notifications = new FakeTelegramNotificationRepository();
        var clientSettings = new FakeClientTelegramSettingsRepository();
        var barberSettings = new FakeBarberNotificationSettingsRepository();
        var bookings = new FakeBookingRepository();
        var telegram = new FakeTelegramSender();
        var clock = new FakeTimeProvider(Now);
        var logger = new RecordingLogger<DeliverPendingTelegramNotificationsHandler>();

        if (clientLinked)
        {
            var settings = ClientTelegramSettings.CreateDefault(CustomerId).Value;
            Assert.True(settings.LinkTelegram(ClientChatId, Now).IsSuccess);
            clientSettings.Seed(settings);
        }

        if (barberLinked)
        {
            var settings = BarberNotificationSettings.CreateDefault(OwnerId).Value;
            Assert.True(settings.LinkTelegram(BarberChatId, Now).IsSuccess);
            barberSettings.Seed(settings);
        }

        var options = new TelegramNotificationsOptions
        {
            Enabled = enabled,
            IntervalSeconds = 60,
            BatchSize = batchSize,
            MaxAttempts = maxAttempts,
            RetentionDays = 30
        };
        var handler = new DeliverPendingTelegramNotificationsHandler(
            notifications,
            clientSettings,
            barberSettings,
            bookings,
            telegram,
            options,
            new FakeTelegramBot(isConfigured: botConfigured),
            new AppOptions { PublicUrl = PublicUrl },
            clock,
            logger);

        return new Context(
            handler,
            notifications,
            clientSettings,
            barberSettings,
            bookings,
            telegram,
            clock,
            logger);
    }

    private sealed record Context(
        DeliverPendingTelegramNotificationsHandler Handler,
        FakeTelegramNotificationRepository Notifications,
        FakeClientTelegramSettingsRepository ClientSettings,
        FakeBarberNotificationSettingsRepository BarberSettings,
        FakeBookingRepository Bookings,
        FakeTelegramSender Telegram,
        FakeTimeProvider Clock,
        RecordingLogger<DeliverPendingTelegramNotificationsHandler> Logger);
}
