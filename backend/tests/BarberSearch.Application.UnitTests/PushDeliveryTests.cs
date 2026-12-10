using BarberSearch.Application.Push;
using BarberSearch.Application.Push.DeliverPendingPushNotifications;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Domain.BarberRequests;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Push;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Тик доставки push-напоминаний: все устройства пользователя, мёртвые токены, повторы
/// и режим разработки без ключей.
/// </summary>
/// <remarks>
/// Часы стоят на 2026-11-15 12:00 UTC. Один тик — одна пачка; повторные попытки тест
/// двигает часами, а не ожиданием, поэтому расписание 1/5/15 минут проверяется целиком.
/// </remarks>
public class PushDeliveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);

    private const string SalonTimeZone = "Asia/Yekaterinburg";

    private static readonly Guid UserId = Guid.CreateVersion7();

    [Fact]
    public async Task Deliver_WithOneDevice_MarksSentAndSendsTheExactRussianText()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);
        Assert.Equal(0, result.Value.Skipped);
        Assert.Equal(0, result.Value.Failed);
        Assert.Equal(PushDelivery.Sent, notification.Delivery);

        var call = Assert.Single(context.Sender.Calls);
        Assert.Equal("device-1", call.Token);
        Assert.Equal("Через час: салон «Барбершоп»", call.Message.Title);
        Assert.Equal("Мастер Иван · Стрижка · сегодня в 17:20", call.Message.Body);
        Assert.Equal(booking.Id, call.Message.BookingId);
    }

    [Fact]
    public async Task Deliver_WithSeveralDevices_SendsOneRequestPerToken()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        context.Notifications.Seed(CreateNotification(booking.Id, startAt));
        context.Tokens.Seed(CreateToken("device-1"));
        context.Tokens.Seed(CreateToken("device-2"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);
        Assert.Equal(2, context.Sender.Calls.Count);
        Assert.Equal(1, context.Sender.Calls.Count(call => call.Token == "device-1"));
        Assert.Equal(1, context.Sender.Calls.Count(call => call.Token == "device-2"));
    }

    [Fact]
    public async Task Deliver_WithoutDevices_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(booking.Id, startAt);
        context.Notifications.Seed(notification);

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal(PushDelivery.Skipped, notification.Delivery);
        Assert.Equal("no registered device", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenTheBookingWasCancelled_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        Assert.True(booking.Cancel().IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking is not confirmed", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenTheBookingWasRescheduled_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        Assert.True(booking.Reschedule(Now.AddHours(2), Now.AddHours(3)).IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking was rescheduled", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenTheBookingIsGone_MarksSkipped()
    {
        var context = CreateContext();
        var notification = CreateNotification(Guid.CreateVersion7(), Now.AddMinutes(20));
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking is not confirmed", notification.LastError);
    }

    [Fact]
    public async Task Deliver_WhenTheVisitAlreadyStarted_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(-1);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("window closed", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WithTokenRejectedAsUnregistered_DeletesTheTokenAndMarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("dead-token"));
        context.Sender.Result = FakePushSender.TokenUnregistered();

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal(PushDelivery.Skipped, notification.Delivery);
        Assert.Equal("no registered device", notification.LastError);
        Assert.Empty(context.Tokens.Items);
    }

    [Fact]
    public async Task Deliver_WithOneValidAndOneDeadToken_DeletesOnlyTheDeadOneAndMarksSent()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("dead-token"));
        context.Tokens.Seed(CreateToken("live-token"));
        context.Sender.OnSend = token => token == "dead-token"
            ? UnitResult.Failure(FakePushSender.TokenUnregistered())
            : UnitResult.Success<Failure>();

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);
        Assert.Equal(PushDelivery.Sent, notification.Delivery);
        var remaining = Assert.Single(context.Tokens.Items);
        Assert.Equal("live-token", remaining.Token);
    }

    [Fact]
    public async Task Deliver_WithTemporaryFailure_RetriesWithBackoffAndFailsAfterFiveAttempts()
    {
        var context = CreateContext();

        // Визит далеко в будущем: повторы занимают 36 минут и не должны упереться
        // в закрытое окно «через час» — иначе проверялось бы не расписание, а пропуск.
        var startAt = Now.AddHours(2);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));
        context.Sender.Result = FakePushSender.TemporaryFailure();

        var first = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.Equal(1, first.Value.Failed);
        Assert.Equal(PushDelivery.Pending, notification.Delivery);
        Assert.Equal(1, notification.DeliveryAttempts);
        Assert.Equal(Now.AddMinutes(1), notification.NextAttemptAt);

        context.Clock.UtcNow = Now.AddMinutes(1);
        await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);
        Assert.Equal(2, notification.DeliveryAttempts);
        Assert.Equal(context.Clock.UtcNow.AddMinutes(5), notification.NextAttemptAt);

        context.Clock.UtcNow = context.Clock.UtcNow.AddMinutes(5);
        await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);
        Assert.Equal(3, notification.DeliveryAttempts);
        Assert.Equal(context.Clock.UtcNow.AddMinutes(15), notification.NextAttemptAt);

        context.Clock.UtcNow = context.Clock.UtcNow.AddMinutes(15);
        await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);
        Assert.Equal(4, notification.DeliveryAttempts);
        Assert.Equal(PushDelivery.Pending, notification.Delivery);

        context.Clock.UtcNow = context.Clock.UtcNow.AddMinutes(15);
        await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.Equal(5, notification.DeliveryAttempts);
        Assert.Equal(PushDelivery.Failed, notification.Delivery);
        Assert.Null(notification.NextAttemptAt);

        // Шестая попытка не берётся в пачку: исчерпанный лимит — терминальное состояние.
        context.Clock.UtcNow = context.Clock.UtcNow.AddMinutes(15);
        var exhausted = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.Equal(0, exhausted.Value.Failed);
        Assert.Equal(0, exhausted.Value.Sent);
    }

    [Fact]
    public async Task Deliver_WithCredentialsFailure_MarksFailedForRetry()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));
        context.Sender.Result = new Failure(Error.Failure(
            "push.unavailable",
            "Push credentials were rejected (HTTP 403)."));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Failed);
        Assert.Equal(PushDelivery.Pending, notification.Delivery);
        Assert.Equal(Now.AddMinutes(1), notification.NextAttemptAt);
        Assert.Equal("push.unavailable", notification.LastError);
    }

    [Fact]
    public async Task Deliver_ForPendingSelfBooking_MarksSentAndUsesTheCreatedType()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreatePendingBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingCreatedByCustomer);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);
        Assert.Equal(PushDelivery.Sent, notification.Delivery);

        // Pending-самозапись — ожидаемое состояние события создания, а не повод для пропуска.
        var call = Assert.Single(context.Sender.Calls);
        Assert.Equal("Вы записались: салон «Барбершоп»", call.Message.Title);
        Assert.Equal("Мастер Иван · Стрижка · сегодня в 17:20", call.Message.Body);
        Assert.Equal(PushMessage.BOOKING_CREATED_TYPE, call.Message.Type);
    }

    [Fact]
    public async Task Deliver_ForBarberCreatedBooking_MarksSentWithTheBarberText()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingCreatedByBarber);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);

        var call = Assert.Single(context.Sender.Calls);
        Assert.Equal("Вас записали: салон «Барбершоп»", call.Message.Title);
        Assert.Equal(PushMessage.BOOKING_CREATED_TYPE, call.Message.Type);
    }

    [Fact]
    public async Task Deliver_WhenCreationBookingIsGone_MarksSkippedWithTheDeletedReason()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var notification = CreateNotification(
            Guid.CreateVersion7(),
            startAt,
            PushNotificationKind.BookingCreatedByCustomer);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking was deleted", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenCreationBookingWasCancelled_MarksSkippedWithTheCancelledReason()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreatePendingBooking(startAt);
        Assert.True(booking.Cancel().IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingCreatedByCustomer);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking is cancelled", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenCreationBookingWasRescheduled_MarksSkippedWithTheRescheduledReason()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreatePendingBooking(startAt);
        Assert.True(booking.Reschedule(Now.AddHours(2), Now.AddHours(3)).IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingCreatedByCustomer);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking was rescheduled", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenCreationVisitAlreadyStarted_MarksSkippedWithTheClosedWindowReason()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(-1);
        var booking = CreatePendingBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingCreatedByCustomer);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("window closed", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenCreationEventIsNotConfigured_LogsTheTextWithoutCallingItAReminder()
    {
        var context = CreateContext(pushConfigured: false, devMode: true);
        var startAt = Now.AddMinutes(20);
        var booking = CreatePendingBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingCreatedByCustomer);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("push is not configured", notification.LastError);

        Assert.Contains(
            context.Logger.Messages,
            message => message.Contains("Вы записались: салон «Барбершоп»", StringComparison.Ordinal)
                       && message.Contains(
                           "Мастер Иван · Стрижка · сегодня в 17:20",
                           StringComparison.Ordinal));
        Assert.All(
            context.Logger.Messages,
            message => Assert.DoesNotContain("reminder", message, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Deliver_WhenPushIsNotConfigured_LogsTheTextOnceAndMarksSkipped()
    {
        var context = CreateContext(pushConfigured: false, devMode: true);
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal(PushDelivery.Skipped, notification.Delivery);
        Assert.Equal("push is not configured", notification.LastError);
        Assert.Empty(context.Sender.Calls);

        Assert.Contains(
            context.Logger.Messages,
            message => message.Contains("Через час: салон «Барбершоп»", StringComparison.Ordinal)
                       && message.Contains(
                           "Мастер Иван · Стрижка · сегодня в 17:20",
                           StringComparison.Ordinal));
        Assert.All(
            context.Logger.Messages,
            message => Assert.DoesNotContain("device-1", message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Deliver_WhenPushIsNotConfiguredOutsideDevelopment_KeepsTheRowPending()
    {
        var context = CreateContext(pushConfigured: false, devMode: false);
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Sent);
        Assert.Equal(0, result.Value.Skipped);
        Assert.Equal(PushDelivery.Pending, notification.Delivery);
        Assert.Null(notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_IgnoresIosTokensAndKeepsThemForTheApnsSlice()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(booking.Id, startAt);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("ios-device", PushPlatform.Ios));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Sent);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("no registered device", notification.LastError);
        Assert.Empty(context.Sender.Calls);
        var remaining = Assert.Single(context.Tokens.Items);
        Assert.Equal(PushPlatform.Ios, remaining.Platform);
    }

    [Fact]
    public async Task Deliver_DoesNotLogTheDeviceToken()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        context.Notifications.Seed(CreateNotification(booking.Id, startAt));
        context.Tokens.Seed(CreateToken("very-secret-device-token"));

        await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.All(
            context.Logger.Messages,
            message => Assert.DoesNotContain(
                "very-secret-device-token",
                message,
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task Deliver_ForConfirmedStatus_SendsTheConfirmationTextAndType()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingConfirmed);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);
        Assert.Equal(PushDelivery.Sent, notification.Delivery);

        var call = Assert.Single(context.Sender.Calls);
        Assert.Equal("Ваша запись подтверждена: салон «Барбершоп»", call.Message.Title);
        Assert.Equal("Мастер Иван · Стрижка · сегодня в 17:20", call.Message.Body);
        Assert.Equal(PushMessage.BOOKING_CONFIRMED_TYPE, call.Message.Type);
    }

    [Fact]
    public async Task Deliver_WhenConfirmedStatusBookingIsNotConfirmed_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreatePendingBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingConfirmed);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking is not confirmed", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenConfirmedStatusBookingIsGone_MarksSkippedAsDeleted()
    {
        var context = CreateContext();
        var notification = CreateNotification(
            Guid.CreateVersion7(),
            Now.AddMinutes(20),
            PushNotificationKind.BookingConfirmed);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking was deleted", notification.LastError);
    }

    [Fact]
    public async Task Deliver_WhenConfirmedStatusBookingWasRescheduled_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        Assert.True(booking.Reschedule(Now.AddHours(2), Now.AddHours(3)).IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingConfirmed);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking was rescheduled", notification.LastError);
    }

    [Fact]
    public async Task Deliver_WhenConfirmedStatusVisitAlreadyStarted_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(-1);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingConfirmed);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("window closed", notification.LastError);
    }

    [Fact]
    public async Task Deliver_ForCancellation_SendsTheCancelledTextAndType()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        Assert.True(booking.Cancel("Барбер заболел").IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingCancelledByBarber);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);

        var call = Assert.Single(context.Sender.Calls);
        Assert.Equal("Ваша запись отменена: салон «Барбершоп»", call.Message.Title);
        Assert.Equal(PushMessage.BOOKING_CANCELLED_TYPE, call.Message.Type);

        // Причина отмены не попадает ни в заголовок, ни в тело.
        Assert.DoesNotContain("Барбер заболел", call.Message.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Барбер заболел", call.Message.Title, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deliver_WhenCancellationBookingIsGone_MarksSkippedAsDeleted()
    {
        var context = CreateContext();
        var notification = CreateNotification(
            Guid.CreateVersion7(),
            Now.AddMinutes(20),
            PushNotificationKind.BookingCancelledByBarber);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking was deleted", notification.LastError);
    }

    [Fact]
    public async Task Deliver_WhenCancellationBookingIsNotCancelled_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingCancelledByBarber);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking is not cancelled", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Delivery_CustomerCancelled_SkipsWhenBookingIsActiveAgain()
    {
        // Событие отмены, созданное клиентом с веба, устарело: визит снова активен
        // (не Cancelled), и сообщение об отмене было бы ложью.
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingCancelledByCustomer);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking is not cancelled", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenCancellationVisitAlreadyStarted_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(-1);
        var booking = CreateConfirmedBooking(startAt);
        Assert.True(booking.Cancel("Барбер заболел").IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingCancelledByBarber);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("window closed", notification.LastError);
    }

    [Fact]
    public async Task Deliver_ForReschedule_SendsTheRescheduledTextWithTheNewStart()
    {
        var context = CreateContext();
        var originalStart = Now.AddMinutes(20);
        var newStart = Now.AddHours(2);
        var booking = CreateConfirmedBooking(originalStart);
        Assert.True(booking.Reschedule(newStart, newStart.AddMinutes(45)).IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            newStart,
            PushNotificationKind.BookingRescheduledByBarber);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);

        var call = Assert.Single(context.Sender.Calls);
        Assert.Equal("Ваша запись перенесена: салон «Барбершоп»", call.Message.Title);
        Assert.Equal("Мастер Иван · Стрижка · сегодня в 19:00", call.Message.Body);
        Assert.Equal(PushMessage.BOOKING_RESCHEDULED_TYPE, call.Message.Type);
    }

    [Fact]
    public async Task Deliver_WhenRescheduleWasSupersededByANewerOne_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        Assert.True(booking.Reschedule(Now.AddHours(2), Now.AddHours(3)).IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingRescheduledByBarber);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking was rescheduled", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenRescheduledVisitIsTerminal_MarksSkippedAsNotActive()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        Assert.True(booking.Cancel("Барбер заболел").IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingRescheduledByBarber);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking is not active", notification.LastError);
    }

    [Fact]
    public async Task Delivery_CustomerRescheduled_SkipsWhenVisitIsTerminal()
    {
        // Клиентский перенос с веба проверяется тем же правилом, что и барберский:
        // завершённый визит двигать уже нечего, событие устарело.
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        Assert.True(booking.Complete().IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingRescheduledByCustomer);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking is not active", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenRescheduleVisitAlreadyStarted_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(-1);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BookingRescheduledByBarber);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("window closed", notification.LastError);
    }

    [Fact]
    public async Task Deliver_ForBarberCreatedPendingBooking_SendsTheBarberCreatedTextAndType()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreatePendingBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BarberBookingCreated,
            "Анна Петрова");
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);
        Assert.Equal(PushDelivery.Sent, notification.Delivery);

        // Мастеру доставляется и Pending-самозапись клиента: подтверждение не требуется.
        var call = Assert.Single(context.Sender.Calls);
        Assert.Equal("Новая запись: Анна Петрова", call.Message.Title);
        Assert.Equal("Стрижка · сегодня в 17:20 · салон «Барбершоп»", call.Message.Body);
        Assert.Equal(PushMessage.BARBER_BOOKING_CREATED_TYPE, call.Message.Type);
    }

    [Fact]
    public async Task Deliver_WhenBarberCreatedBookingWasCancelled_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreatePendingBooking(startAt);
        Assert.True(booking.Cancel().IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BarberBookingCreated);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking is cancelled", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenBarberCreatedBookingIsGone_MarksSkippedAsDeleted()
    {
        var context = CreateContext();
        var notification = CreateNotification(
            Guid.CreateVersion7(),
            Now.AddMinutes(20),
            PushNotificationKind.BarberBookingCreated);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking was deleted", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenBarberCreatedBookingWasRescheduled_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreatePendingBooking(startAt);
        Assert.True(booking.Reschedule(Now.AddHours(2), Now.AddHours(3)).IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BarberBookingCreated);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking was rescheduled", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenBarberCreatedVisitAlreadyStarted_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(-1);
        var booking = CreatePendingBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BarberBookingCreated);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("window closed", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_ForBarberCancellation_SendsTheBarberCancelledTextAndType()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        Assert.True(booking.Cancel("Клиент передумал").IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BarberBookingCancelled,
            "Анна Петрова");
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);
        Assert.Equal(PushDelivery.Sent, notification.Delivery);

        var call = Assert.Single(context.Sender.Calls);
        Assert.Equal("Запись отменена: Анна Петрова", call.Message.Title);
        Assert.Equal("Стрижка · сегодня в 17:20 · салон «Барбершоп»", call.Message.Body);
        Assert.Equal(PushMessage.BARBER_BOOKING_CANCELLED_TYPE, call.Message.Type);

        // Причина отмены не попадает ни в заголовок, ни в тело.
        Assert.DoesNotContain("Клиент передумал", call.Message.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deliver_WhenBarberCancellationBookingIsActiveAgain_MarksSkipped()
    {
        // Отмена устарела: визит снова активен (не Cancelled), сообщение об отмене было бы ложью.
        var context = CreateContext();
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BarberBookingCancelled);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking is not cancelled", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenBarberCancellationBookingIsGone_MarksSkippedAsDeleted()
    {
        var context = CreateContext();
        var notification = CreateNotification(
            Guid.CreateVersion7(),
            Now.AddMinutes(20),
            PushNotificationKind.BarberBookingCancelled);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("booking was deleted", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenBarberCancellationVisitAlreadyStarted_MarksSkipped()
    {
        var context = CreateContext();
        var startAt = Now.AddMinutes(-1);
        var booking = CreateConfirmedBooking(startAt);
        Assert.True(booking.Cancel("Клиент передумал").IsSuccess);
        context.Bookings.Add(booking);
        var notification = CreateNotification(
            booking.Id,
            startAt,
            PushNotificationKind.BarberBookingCancelled);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("window closed", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_ForApprovedBarberRequest_SendsTheApprovedTextWithoutABookingId()
    {
        var context = CreateContext();
        var request = CreateBarberRequest(approved: true);
        context.BarberRequests.Add(request);
        var notification = CreateBarberRequestNotification(
            request.Id,
            PushNotificationKind.BarberRequestApproved);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);
        Assert.Equal(0, result.Value.Skipped);
        Assert.Equal(PushDelivery.Sent, notification.Delivery);

        var call = Assert.Single(context.Sender.Calls);
        Assert.Equal("Заявка на мастера одобрена", call.Message.Title);
        Assert.Equal(
            "Профиль мастера открыт. Войдите снова, чтобы начать работу.",
            call.Message.Body);
        Assert.Equal(PushMessage.BARBER_REQUEST_APPROVED_TYPE, call.Message.Type);
        Assert.Null(call.Message.BookingId);

        // Заявка — не визит: бронь не читается вовсе, окно и перенос не проверяются.
        Assert.DoesNotContain("getById", context.Bookings.Operations);
        Assert.Empty(context.Bookings.Bookings);
    }

    [Fact]
    public async Task Deliver_ForRejectedBarberRequest_SendsTheRejectedText()
    {
        var context = CreateContext();
        var request = CreateBarberRequest(approved: false);
        context.BarberRequests.Add(request);
        var notification = CreateBarberRequestNotification(
            request.Id,
            PushNotificationKind.BarberRequestRejected);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Sent);
        Assert.Equal(PushDelivery.Sent, notification.Delivery);

        var call = Assert.Single(context.Sender.Calls);
        Assert.Equal("Заявка на мастера отклонена", call.Message.Title);
        Assert.Equal(
            "Причину можно посмотреть в разделе «Стать мастером».",
            call.Message.Body);
        Assert.Equal(PushMessage.BARBER_REQUEST_REJECTED_TYPE, call.Message.Type);
        Assert.Null(call.Message.BookingId);

        // Причина отказа в текст не попадает, даже если она сохранена в заявке.
        Assert.DoesNotContain("Мало опыта", call.Message.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Мало опыта", call.Message.Title, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deliver_WhenBarberRequestIsGone_MarksSkippedAsDeleted()
    {
        var context = CreateContext();
        var notification = CreateBarberRequestNotification(
            Guid.CreateVersion7(),
            PushNotificationKind.BarberRequestApproved);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("barber request was deleted", notification.LastError);
        Assert.Empty(context.Sender.Calls);
        Assert.DoesNotContain("getById", context.Bookings.Operations);
    }

    [Fact]
    public async Task Deliver_WhenApprovedBarberRequestIsNotApproved_MarksSkipped()
    {
        var context = CreateContext();
        var request = CreateBarberRequest(approved: false);
        context.BarberRequests.Add(request);
        var notification = CreateBarberRequestNotification(
            request.Id,
            PushNotificationKind.BarberRequestApproved);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("barber request is not approved", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Fact]
    public async Task Deliver_WhenRejectedBarberRequestIsNotRejected_MarksSkipped()
    {
        var context = CreateContext();
        var request = CreateBarberRequest(approved: true);
        context.BarberRequests.Add(request);
        var notification = CreateBarberRequestNotification(
            request.Id,
            PushNotificationKind.BarberRequestRejected);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("barber request is not rejected", notification.LastError);
        Assert.Empty(context.Sender.Calls);
    }

    [Theory]
    [InlineData(PushNotificationKind.BarberRequestApproved, "barber request approval event")]
    [InlineData(PushNotificationKind.BarberRequestRejected, "barber request rejection event")]
    public async Task Deliver_WhenBarberRequestEventIsNotConfigured_LogsTheRequestIdAndKind(
        PushNotificationKind kind,
        string label)
    {
        var context = CreateContext(pushConfigured: false, devMode: true);
        var request = CreateBarberRequest(
            approved: kind == PushNotificationKind.BarberRequestApproved);
        context.BarberRequests.Add(request);
        var notification = CreateBarberRequestNotification(request.Id, kind);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("push is not configured", notification.LastError);

        Assert.Contains(
            context.Logger.Messages,
            message => message.Contains(label, StringComparison.Ordinal)
                       && message.Contains(request.Id.ToString("D"), StringComparison.Ordinal));

        // У решения по заявке нет брони: нулевой bookingId в журнал не попадает.
        Assert.All(
            context.Logger.Messages,
            message => Assert.DoesNotContain(
                Guid.Empty.ToString("D"),
                message,
                StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(PushNotificationKind.BookingConfirmed, "confirmation event")]
    [InlineData(PushNotificationKind.BookingCancelledByBarber, "cancellation event")]
    [InlineData(PushNotificationKind.BookingCancelledByCustomer, "cancellation event")]
    [InlineData(PushNotificationKind.BookingRescheduledByBarber, "reschedule event")]
    [InlineData(PushNotificationKind.BookingRescheduledByCustomer, "reschedule event")]
    [InlineData(PushNotificationKind.BarberBookingCreated, "barber creation event")]
    [InlineData(PushNotificationKind.BarberBookingCancelled, "barber cancellation event")]
    public async Task Deliver_WhenStatusEventIsNotConfigured_LogsItsKindName(
        PushNotificationKind kind,
        string label)
    {
        var context = CreateContext(pushConfigured: false, devMode: true);
        var startAt = Now.AddMinutes(20);
        var booking = CreateConfirmedBooking(startAt);
        if (kind is PushNotificationKind.BookingCancelledByBarber
            or PushNotificationKind.BookingCancelledByCustomer
            or PushNotificationKind.BarberBookingCancelled)
        {
            Assert.True(booking.Cancel("Барбер заболел").IsSuccess);
        }

        context.Bookings.Add(booking);
        var notification = CreateNotification(booking.Id, startAt, kind);
        context.Notifications.Seed(notification);
        context.Tokens.Seed(CreateToken("device-1"));

        var result = await context.Handler.Handle(
            new DeliverPendingPushNotificationsCommand(),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("push is not configured", notification.LastError);
        Assert.Contains(
            context.Logger.Messages,
            message => message.Contains(label, StringComparison.Ordinal));
        if (kind is not PushNotificationKind.BarberBookingCreated)
        {
            // «barber creation event» содержит «creation event» по построению; для остальных
            // видов журнал не должен называть событие созданием.
            Assert.All(
                context.Logger.Messages,
                message => Assert.DoesNotContain(
                    "creation event",
                    message,
                    StringComparison.OrdinalIgnoreCase));
        }
    }

    private static Booking CreateConfirmedBooking(DateTimeOffset startAt)
    {
        var booking = Booking.Create(
            UserId,
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            startAt,
            startAt.AddMinutes(45),
            1500m,
            $"key-{Guid.NewGuid()}").Value;

        Assert.True(booking.Confirm().IsSuccess);

        return booking;
    }

    private static Booking CreatePendingBooking(DateTimeOffset startAt)
        => Booking.Create(
            UserId,
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            startAt,
            startAt.AddMinutes(45),
            1500m,
            $"key-{Guid.NewGuid()}").Value;

    private static PushNotification CreateNotification(
        Guid bookingId,
        DateTimeOffset startAt,
        PushNotificationKind kind = PushNotificationKind.Reminder,
        string? customerName = null)
        => PushNotification.Create(
            kind,
            UserId,
            bookingId,
            startAt,
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            customerName).Value;

    private static PushNotification CreateBarberRequestNotification(
        Guid barberRequestId,
        PushNotificationKind kind)
        => PushNotification.CreateForBarberRequest(
            kind,
            UserId,
            barberRequestId).Value;

    private static BarberRequest CreateBarberRequest(bool approved)
    {
        var request = BarberRequest.Create(
            UserId,
            "Алексей Смирнов",
            7,
            "Москва",
            "Стригу с 2015 года.",
            hasSalon: false,
            Now.AddDays(-1),
            "9991234567").Value;

        if (approved)
        {
            Assert.True(request.Approve(Guid.CreateVersion7(), Now.AddHours(-1)).IsSuccess);
        }
        else
        {
            Assert.True(request.Reject(Guid.CreateVersion7(), "Мало опыта", Now.AddHours(-1)).IsSuccess);
        }

        return request;
    }

    private static PushDeviceToken CreateToken(
        string token,
        PushPlatform platform = PushPlatform.Android)
        => PushDeviceToken.Register(UserId, token, platform, Now.AddMinutes(-5)).Value;

    private static Context CreateContext(bool pushConfigured = true, bool devMode = false)
    {
        var notifications = new FakePushNotificationRepository();
        var tokens = new FakePushDeviceTokenRepository();
        var bookings = new FakeBookingRepository();
        var barberRequests = new FakeBarberRequestRepository();
        var sender = new FakePushSender { IsConfigured = pushConfigured };
        var clock = new FakeTimeProvider(Now);
        var logger = new RecordingLogger<DeliverPendingPushNotificationsHandler>();

        var handler = new DeliverPendingPushNotificationsHandler(
            notifications,
            tokens,
            bookings,
            barberRequests,
            sender,
            new PushOptions
            {
                Enabled = true,
                DevMode = devMode,
                BatchSize = 20,
                MaxAttempts = 5
            },
            clock,
            logger);

        return new Context(
            handler,
            notifications,
            tokens,
            bookings,
            barberRequests,
            sender,
            clock,
            logger);
    }

    private sealed record Context(
        DeliverPendingPushNotificationsHandler Handler,
        FakePushNotificationRepository Notifications,
        FakePushDeviceTokenRepository Tokens,
        FakeBookingRepository Bookings,
        FakeBarberRequestRepository BarberRequests,
        FakePushSender Sender,
        FakeTimeProvider Clock,
        RecordingLogger<DeliverPendingPushNotificationsHandler> Logger);
}
