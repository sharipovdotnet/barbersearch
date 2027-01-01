using BarberSearch.Domain;
using BarberSearch.Domain.TelegramNotifications;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Telegram-уведомление: фабрика-снимок без имени клиента и переходы доставки, включая
/// бюджет попыток и обрезку диагностической строки.
/// </summary>
/// <remarks>
/// Предел попыток и расписание повторов — политика Application, поэтому момент следующей
/// попытки передаётся в <c>MarkFailed</c>; домен только согласованно применяет её и на
/// последней попытке ставит терминальное <c>Failed</c>.
/// </remarks>
public class TelegramNotificationTests
{
    private static readonly DateTimeOffset StartAt = new(2026, 12, 15, 14, 30, 0, TimeSpan.Zero);

    private static readonly Guid UserId = Guid.CreateVersion7();

    private static readonly Guid BookingId = Guid.CreateVersion7();

    [Theory]
    [InlineData(TelegramNotificationKind.Reminder)]
    [InlineData(TelegramNotificationKind.BookingCreatedByCustomer)]
    [InlineData(TelegramNotificationKind.BookingCreatedByBarber)]
    [InlineData(TelegramNotificationKind.BookingConfirmed)]
    [InlineData(TelegramNotificationKind.BookingCancelledByBarber)]
    [InlineData(TelegramNotificationKind.BookingRescheduledByBarber)]
    [InlineData(TelegramNotificationKind.BookingCancelledByCustomer)]
    [InlineData(TelegramNotificationKind.BookingRescheduledByCustomer)]
    [InlineData(TelegramNotificationKind.BarberBookingCreated)]
    [InlineData(TelegramNotificationKind.BarberBookingCancelled)]
    public void Create_WithEveryKind_StartsPendingWithTheSnapshot(TelegramNotificationKind kind)
    {
        var result = TelegramNotification.Create(
            kind,
            UserId,
            BookingId,
            StartAt,
            " Барбершоп ",
            " Иван ",
            " Стрижка ",
            " Asia/Yekaterinburg ");

        Assert.True(result.IsSuccess);

        var notification = result.Value;

        Assert.Equal(kind, notification.Kind);
        Assert.Equal(UserId, notification.UserId);
        Assert.Equal(BookingId, notification.BookingId);
        Assert.Equal(StartAt, notification.StartAt);
        Assert.Equal("Барбершоп", notification.SalonName);
        Assert.Equal("Иван", notification.BarberName);
        Assert.Equal("Стрижка", notification.ServiceName);
        Assert.Equal("Asia/Yekaterinburg", notification.SalonTimeZoneId);
        Assert.Equal(TelegramNotificationDelivery.Pending, notification.Delivery);
        Assert.Equal(0, notification.DeliveryAttempts);
        Assert.Null(notification.NextAttemptAt);
        Assert.Null(notification.LastError);
    }

    [Fact]
    public void Create_WithoutRecipientBookingAndTime_ReturnsAllErrors()
    {
        var result = TelegramNotification.Create(
            (TelegramNotificationKind)99,
            Guid.Empty,
            Guid.Empty,
            default,
            null,
            null,
            null,
            null);

        Assert.True(result.IsFailure);
        Assert.Equal(4, result.Error.Errors.Count);
        Assert.All(
            result.Error.Errors,
            error => Assert.Equal("telegramNotification.create.invalid", error.Code));
        Assert.All(
            result.Error.Errors,
            error => Assert.Equal(ErrorType.VALIDATION, error.Type));
    }

    [Fact]
    public void Create_WithTooLongSnapshots_ReturnsEachFieldError()
    {
        var result = TelegramNotification.Create(
            TelegramNotificationKind.Reminder,
            UserId,
            BookingId,
            StartAt,
            new string('s', Constants.MAX_NOTIFICATION_SALON_NAME_LENGTH + 1),
            new string('b', Constants.MAX_NOTIFICATION_BARBER_NAME_LENGTH + 1),
            new string('v', Constants.MAX_NOTIFICATION_SERVICE_NAME_LENGTH + 1),
            new string('z', Constants.MAX_NOTIFICATION_TIME_ZONE_ID_LENGTH + 1));

        Assert.True(result.IsFailure);
        Assert.Equal(4, result.Error.Errors.Count);
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "telegramNotification.create.salonName");
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "telegramNotification.create.barberName");
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "telegramNotification.create.serviceName");
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "telegramNotification.create.salonTimeZoneId");
    }

    [Fact]
    public void Create_WithBlankSnapshots_StoresNulls()
    {
        var result = TelegramNotification.Create(
            TelegramNotificationKind.BarberBookingCreated,
            UserId,
            BookingId,
            StartAt,
            "   ",
            "",
            null,
            "\t");

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.SalonName);
        Assert.Null(result.Value.BarberName);
        Assert.Null(result.Value.ServiceName);
        Assert.Null(result.Value.SalonTimeZoneId);
    }

    [Fact]
    public void Create_WithUndefinedKind_ReturnsValidationError()
    {
        var result = TelegramNotification.Create(
            (TelegramNotificationKind)99,
            UserId,
            BookingId,
            StartAt,
            "Барбершоп",
            "Иван",
            "Стрижка",
            "Asia/Yekaterinburg");

        Assert.True(result.IsFailure);
        Assert.Equal(
            "telegramNotification.create.invalid",
            result.Error.Errors.Single().Code);
    }

    [Fact]
    public void MarkSent_FromPending_BecomesSentAndClearsNextAttempt()
    {
        var notification = Create();
        Assert.True(notification.MarkFailed("notification.telegram.send", StartAt).IsSuccess);
        Assert.NotNull(notification.NextAttemptAt);

        var result = notification.MarkSent();

        Assert.True(result.IsSuccess);
        Assert.Equal(TelegramNotificationDelivery.Sent, notification.Delivery);
        Assert.Null(notification.NextAttemptAt);
        Assert.Equal("notification.telegram.send", notification.LastError);
        Assert.Equal(1, notification.DeliveryAttempts);
    }

    [Fact]
    public void MarkSent_FromTerminalState_ReturnsConflict()
    {
        var notification = Create();
        Assert.True(notification.MarkSkipped("telegram is not linked").IsSuccess);

        var result = notification.MarkSent();

        Assert.True(result.IsFailure);
        Assert.Equal(
            "telegramNotification.markSent.invalidStatus",
            result.Error.Errors[0].Code);
        Assert.Equal(ErrorType.CONFLICT, result.Error.Errors[0].Type);
    }

    [Fact]
    public void MarkSkipped_FromPending_StoresTheReasonWithoutPersonalData()
    {
        var notification = Create();

        var result = notification.MarkSkipped("  booking is not confirmed  ");

        Assert.True(result.IsSuccess);
        Assert.Equal(TelegramNotificationDelivery.Skipped, notification.Delivery);
        Assert.Equal("booking is not confirmed", notification.LastError);
        Assert.Null(notification.NextAttemptAt);
    }

    [Fact]
    public void MarkSkipped_WithBlankReason_StoresNull()
    {
        var notification = Create();

        Assert.True(notification.MarkSkipped("   ").IsSuccess);

        Assert.Null(notification.LastError);
        Assert.Equal(TelegramNotificationDelivery.Skipped, notification.Delivery);
    }

    [Fact]
    public void MarkSkipped_FromTerminalState_ReturnsConflict()
    {
        var notification = Create();
        Assert.True(notification.MarkSent().IsSuccess);

        var result = notification.MarkSkipped("booking was deleted");

        Assert.True(result.IsFailure);
        Assert.Equal(
            "telegramNotification.markSkipped.invalidStatus",
            result.Error.Errors[0].Code);
    }

    [Fact]
    public void MarkFailed_BeforeTheLimit_StaysPendingAndSchedulesTheNextAttempt()
    {
        var notification = Create();
        var nextAttemptAt = StartAt.AddMinutes(1);

        var result = notification.MarkFailed("notification.telegram.send", nextAttemptAt);

        Assert.True(result.IsSuccess);
        Assert.Equal(TelegramNotificationDelivery.Pending, notification.Delivery);
        Assert.Equal(1, notification.DeliveryAttempts);
        Assert.Equal(nextAttemptAt, notification.NextAttemptAt);
        Assert.Equal("notification.telegram.send", notification.LastError);
    }

    [Fact]
    public void MarkFailed_OnTheFifthAttempt_BecomesTerminalFailed()
    {
        var notification = Create();

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            Assert.True(
                notification.MarkFailed("notification.telegram.send", StartAt).IsSuccess);
            Assert.Equal(TelegramNotificationDelivery.Pending, notification.Delivery);
        }

        var result = notification.MarkFailed(
            "notification.telegram.send",
            StartAt.AddMinutes(15));

        Assert.True(result.IsSuccess);
        Assert.Equal(TelegramNotificationDelivery.Failed, notification.Delivery);
        Assert.Equal(5, notification.DeliveryAttempts);
        Assert.Null(notification.NextAttemptAt);
    }

    [Fact]
    public void MarkFailed_WithASmallerConfiguredBudget_FailsEarlier()
    {
        var notification = Create();

        Assert.True(
            notification.MarkFailed("notification.telegram.send", StartAt, maxAttempts: 2)
                .IsSuccess);
        Assert.Equal(TelegramNotificationDelivery.Pending, notification.Delivery);

        Assert.True(
            notification.MarkFailed("notification.telegram.send", StartAt, maxAttempts: 2)
                .IsSuccess);

        Assert.Equal(TelegramNotificationDelivery.Failed, notification.Delivery);
        Assert.Equal(2, notification.DeliveryAttempts);
        Assert.Null(notification.NextAttemptAt);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(100, Constants.MAX_NOTIFICATION_DELIVERY_ATTEMPTS)]
    public void MarkFailed_ClampsTheAttemptBudgetToTheDomainLimit(
        int configuredMaxAttempts,
        int expectedAttempts)
    {
        var notification = Create();

        for (var attempt = 1; attempt <= expectedAttempts; attempt++)
        {
            Assert.True(
                notification.MarkFailed(
                    "notification.telegram.send",
                    StartAt,
                    configuredMaxAttempts).IsSuccess);
        }

        Assert.Equal(TelegramNotificationDelivery.Failed, notification.Delivery);
        Assert.Equal(expectedAttempts, notification.DeliveryAttempts);
    }

    [Fact]
    public void MarkFailed_TrimsTheDiagnosticStringToTheColumnLimit()
    {
        var notification = Create();
        var error = new string('e', Constants.MAX_NOTIFICATION_LAST_ERROR_LENGTH + 100);

        Assert.True(notification.MarkFailed(error, StartAt).IsSuccess);

        Assert.NotNull(notification.LastError);
        Assert.Equal(Constants.MAX_NOTIFICATION_LAST_ERROR_LENGTH, notification.LastError!.Length);
    }

    [Fact]
    public void MarkFailed_WithBlankError_StoresNull()
    {
        var notification = Create();

        Assert.True(notification.MarkFailed("   ", StartAt).IsSuccess);

        Assert.Null(notification.LastError);
    }

    [Fact]
    public void MarkFailed_AfterTerminalState_ReturnsConflict()
    {
        var notification = Create();
        Assert.True(notification.MarkSent().IsSuccess);

        var result = notification.MarkFailed("notification.telegram.send", StartAt);

        Assert.True(result.IsFailure);
        Assert.Equal(
            "telegramNotification.markFailed.invalidStatus",
            result.Error.Errors[0].Code);
    }

    [Fact]
    public void TelegramNotificationKind_Values_AreStableForTheDatabaseConstraint()
    {
        // Числа совпадают с PushNotificationKind 1–10 и попадают в check
        // ck_telegram_notifications_kind: менять их без миграции нельзя.
        Assert.Equal(1, (int)TelegramNotificationKind.Reminder);
        Assert.Equal(2, (int)TelegramNotificationKind.BookingCreatedByCustomer);
        Assert.Equal(3, (int)TelegramNotificationKind.BookingCreatedByBarber);
        Assert.Equal(4, (int)TelegramNotificationKind.BookingConfirmed);
        Assert.Equal(5, (int)TelegramNotificationKind.BookingCancelledByBarber);
        Assert.Equal(6, (int)TelegramNotificationKind.BookingRescheduledByBarber);
        Assert.Equal(7, (int)TelegramNotificationKind.BookingCancelledByCustomer);
        Assert.Equal(8, (int)TelegramNotificationKind.BookingRescheduledByCustomer);
        Assert.Equal(9, (int)TelegramNotificationKind.BarberBookingCreated);
        Assert.Equal(10, (int)TelegramNotificationKind.BarberBookingCancelled);
    }

    [Fact]
    public void TelegramNotificationDelivery_Values_AreStableForTheDatabaseConstraint()
    {
        Assert.Equal(0, (int)TelegramNotificationDelivery.Pending);
        Assert.Equal(1, (int)TelegramNotificationDelivery.Sent);
        Assert.Equal(2, (int)TelegramNotificationDelivery.Skipped);
        Assert.Equal(3, (int)TelegramNotificationDelivery.Failed);
    }

    private static TelegramNotification Create()
        => TelegramNotification.Create(
            TelegramNotificationKind.Reminder,
            UserId,
            BookingId,
            StartAt,
            "Барбершоп",
            "Иван",
            "Стрижка",
            "Asia/Yekaterinburg").Value;
}
