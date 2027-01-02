using BarberSearch.Application.Push.BookingStatus;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Notifications;
using BarberSearch.Domain.TelegramNotifications;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Постановка Telegram-событий о брони: гейты канала, бота и поверхности, получатель
/// клиентских и мастерских видов, self-booking и гость, дедупликация и снимок.
/// </summary>
/// <remarks>
/// Уведомитель не собирает текст и не ходит в сеть: тест проверяет строки очереди (вид,
/// получатель, снимок), а точные тексты живут в <c>TelegramNotificationMessagesTests</c>.
/// </remarks>
public class TelegramBookingNotifierTests
{
    private static readonly DateTimeOffset StartAt = new(2026, 12, 20, 14, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task Created_WhenChannelDisabled_DoesNothing()
    {
        var context = CreateContext(enabled: false);

        var result = await context.Notifier.NotifyCreatedAsync(
            CreateBooking(context),
            createdByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, context.Source.GetSnapshotCalls);
        Assert.Equal(0, context.Notifications.AddCalls);
        Assert.Empty(context.Notifications.Items);
        Assert.DoesNotContain("owner", context.Profiles.LoadCalls);
    }

    [Fact]
    public async Task Created_WhenBotIsNotConfigured_DoesNothing()
    {
        var context = CreateContext(botConfigured: false);

        var result = await context.Notifier.NotifyCreatedAsync(
            CreateBooking(context),
            createdByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, context.Source.GetSnapshotCalls);
        Assert.Equal(0, context.Notifications.AddCalls);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Created_ByCustomerFromWeb_EnqueuesBothSides()
    {
        var context = CreateContext();
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyCreatedAsync(
            booking,
            createdByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, context.Notifications.Items.Count);
        Assert.Equal(2, context.Notifications.AddCalls);
        Assert.Equal(2, context.Source.GetSnapshotCalls);
        Assert.Contains("owner", context.Profiles.LoadCalls);

        var customer = Assert.Single(
            context.Notifications.Items,
            notification => notification.Kind == TelegramNotificationKind.BookingCreatedByCustomer);
        Assert.Equal(context.CustomerId, customer.UserId);
        Assert.Equal(booking.Id, customer.BookingId);
        Assert.Equal(StartAt, customer.StartAt);
        Assert.Equal("Барбершоп", customer.SalonName);
        Assert.Equal("Иван", customer.BarberName);
        Assert.Equal("Стрижка", customer.ServiceName);
        Assert.Equal("Asia/Yekaterinburg", customer.SalonTimeZoneId);
        Assert.Equal(TelegramNotificationDelivery.Pending, customer.Delivery);

        var barber = Assert.Single(
            context.Notifications.Items,
            notification => notification.Kind == TelegramNotificationKind.BarberBookingCreated);
        Assert.Equal(context.OwnerId, barber.UserId);
        Assert.Equal(booking.Id, barber.BookingId);
        Assert.Equal(StartAt, barber.StartAt);
        Assert.Equal("Барбершоп", barber.SalonName);
    }

    [Fact]
    public async Task Created_ByCustomerFromApp_EnqueuesBarberOnly()
    {
        var context = CreateContext(isMobileApp: true);
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyCreatedAsync(
            booking,
            createdByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, context.Source.GetSnapshotCalls);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BarberBookingCreated, notification.Kind);
        Assert.Equal(context.OwnerId, notification.UserId);
    }

    [Fact]
    public async Task Created_ByBarberFromWeb_EnqueuesCustomerOnly()
    {
        var context = CreateContext();
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyCreatedAsync(
            booking,
            createdByBarber: true,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, context.Source.GetSnapshotCalls);
        Assert.DoesNotContain("owner", context.Profiles.LoadCalls);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BookingCreatedByBarber, notification.Kind);
        Assert.Equal(context.CustomerId, notification.UserId);
    }

    [Fact]
    public async Task Created_ByBarberFromApp_StillEnqueuesCustomer()
    {
        // Заголовок приложения не гейтит ручную запись сотрудника: клиент о ней не знал.
        var context = CreateContext(isMobileApp: true);
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyCreatedAsync(
            booking,
            createdByBarber: true,
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BookingCreatedByBarber, notification.Kind);
        Assert.Equal(context.CustomerId, notification.UserId);
    }

    [Fact]
    public async Task Created_WhenClientChatIsNotLinked_EnqueuesBarberOnly()
    {
        var context = CreateContext(clientLinked: false, barberLinked: true);
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyCreatedAsync(
            booking,
            createdByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, context.Source.GetSnapshotCalls);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BarberBookingCreated, notification.Kind);
        Assert.Equal(context.OwnerId, notification.UserId);
    }

    [Fact]
    public async Task Created_WhenBarberChatIsNotLinked_EnqueuesCustomerOnly()
    {
        var context = CreateContext(clientLinked: true, barberLinked: false);
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyCreatedAsync(
            booking,
            createdByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, context.Source.GetSnapshotCalls);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BookingCreatedByCustomer, notification.Kind);
        Assert.Equal(context.CustomerId, notification.UserId);
    }

    [Fact]
    public async Task Created_ByGuestSelf_EnqueuesBarberOnly()
    {
        var context = CreateContext();
        var booking = CreateGuestBooking(context);

        var result = await context.Notifier.NotifyCreatedAsync(
            booking,
            createdByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BarberBookingCreated, notification.Kind);
        Assert.Equal(context.OwnerId, notification.UserId);
    }

    [Fact]
    public async Task Created_ByBarberForGuest_EnqueuesNothing()
    {
        var context = CreateContext();
        var booking = CreateGuestBooking(context);

        var result = await context.Notifier.NotifyCreatedAsync(
            booking,
            createdByBarber: true,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, context.Source.GetSnapshotCalls);
        Assert.Equal(0, context.Notifications.AddCalls);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Created_SelfBookingByOwner_EnqueuesCustomerOnly()
    {
        var ownerId = Guid.CreateVersion7();
        var context = CreateContext(customerId: ownerId, ownerId: ownerId);
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyCreatedAsync(
            booking,
            createdByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, context.Source.GetSnapshotCalls);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BookingCreatedByCustomer, notification.Kind);
        Assert.Equal(ownerId, notification.UserId);
    }

    [Fact]
    public async Task Created_Twice_Deduplicates()
    {
        var context = CreateContext();
        var booking = CreateBooking(context);

        var first = await context.Notifier.NotifyCreatedAsync(
            booking,
            createdByBarber: false,
            CancellationToken.None);
        var second = await context.Notifier.NotifyCreatedAsync(
            booking,
            createdByBarber: false,
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(2, context.Notifications.Items.Count);
        Assert.Equal(4, context.Notifications.AddCalls);
    }

    [Fact]
    public async Task Created_WhenBarberRemindersAreDisabled_StillEnqueuesTheMasterEvent()
    {
        // Флаг barber_notification_settings.IsEnabled относится к напоминаниям и дайджесту,
        // а не к новым мастерским событиям Telegram: их включает привязанный чат и канал.
        var context = CreateContext(clientLinked: false, barberLinked: true);
        var barberSettings = Assert.Single(context.BarberSettings.All);
        Assert.True(
            barberSettings.Update(false, false, new TimeOnly(8, 0), 30).IsSuccess);
        Assert.True(barberSettings.IsTelegramLinked);

        var result = await context.Notifier.NotifyCreatedAsync(
            CreateBooking(context),
            createdByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BarberBookingCreated, notification.Kind);
        Assert.Equal(context.OwnerId, notification.UserId);
    }

    [Fact]
    public async Task Created_WithoutSnapshot_EnqueuesTheDegradedRow()
    {
        var context = CreateContext(barberLinked: false);
        context.Source.Snapshot = null;

        var result = await context.Notifier.NotifyCreatedAsync(
            CreateBooking(context),
            createdByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Null(notification.SalonName);
        Assert.Null(notification.BarberName);
        Assert.Null(notification.ServiceName);
        Assert.Null(notification.SalonTimeZoneId);
    }

    [Fact]
    public async Task Created_WhenSnapshotFails_ReturnsFailureAndWritesNothing()
    {
        var context = CreateContext(barberLinked: false);
        context.Source.SnapshotFailure = new Failure(
            Error.Failure("internal.database", "The snapshot could not be read."));

        var result = await context.Notifier.NotifyCreatedAsync(
            CreateBooking(context),
            createdByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("internal.database", result.Error.Errors[0].Code);
        Assert.Equal(0, context.Notifications.AddCalls);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Created_WhenRepositoryFails_ReturnsFailure()
    {
        var context = CreateContext(barberLinked: false);
        context.Notifications.OnAdd = _ => new Failure(
            Error.Failure("internal.database", "The Telegram notification could not be saved."));

        var result = await context.Notifier.NotifyCreatedAsync(
            CreateBooking(context),
            createdByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("internal.database", result.Error.Errors[0].Code);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Created_WhenProfileOwnerIsMissing_ReturnsFailureButKeepsTheCustomerEvent()
    {
        var context = CreateContext(barberLinked: true);
        var booking = CreateBooking(context, profileId: Guid.CreateVersion7());

        var result = await context.Notifier.NotifyCreatedAsync(
            booking,
            createdByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NOT_FOUND, result.Error.Errors[0].Type);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BookingCreatedByCustomer, notification.Kind);
    }

    [Fact]
    public async Task Status_Confirmed_EnqueuesCustomerOnly()
    {
        var context = CreateContext();
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.Confirmed,
            cancelledByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, context.Source.GetSnapshotCalls);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BookingConfirmed, notification.Kind);
        Assert.Equal(context.CustomerId, notification.UserId);
    }

    [Theory]
    [InlineData(BookingStatusChange.Confirmed, TelegramNotificationKind.BookingConfirmed)]
    [InlineData(BookingStatusChange.CancelledByBarber, TelegramNotificationKind.BookingCancelledByBarber)]
    [InlineData(BookingStatusChange.RescheduledByBarber, TelegramNotificationKind.BookingRescheduledByBarber)]
    [InlineData(BookingStatusChange.CancelledByCustomer, TelegramNotificationKind.BookingCancelledByCustomer)]
    [InlineData(BookingStatusChange.RescheduledByCustomer, TelegramNotificationKind.BookingRescheduledByCustomer)]
    public async Task Status_CustomerEventKind_MatchesTheChange(
        BookingStatusChange change,
        TelegramNotificationKind expectedKind)
    {
        var context = CreateContext(barberLinked: false);
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyStatusAsync(
            booking,
            change,
            cancelledByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(expectedKind, notification.Kind);
        Assert.Equal(context.CustomerId, notification.UserId);
    }

    [Fact]
    public async Task Status_CancelledByCustomerFromWeb_EnqueuesBothSides()
    {
        var context = CreateContext();
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.CancelledByCustomer,
            cancelledByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, context.Notifications.Items.Count);

        var customer = Assert.Single(
            context.Notifications.Items,
            notification => notification.Kind == TelegramNotificationKind.BookingCancelledByCustomer);
        Assert.Equal(context.CustomerId, customer.UserId);

        var barber = Assert.Single(
            context.Notifications.Items,
            notification => notification.Kind == TelegramNotificationKind.BarberBookingCancelled);
        Assert.Equal(context.OwnerId, barber.UserId);
    }

    [Fact]
    public async Task Status_CancelledByCustomerFromApp_NotifiesBarberOnly()
    {
        var context = CreateContext(isMobileApp: true);
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.CancelledByCustomer,
            cancelledByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BarberBookingCancelled, notification.Kind);
        Assert.Equal(context.OwnerId, notification.UserId);
    }

    [Fact]
    public async Task Status_CancelledByAdminFromApp_EnqueuesBothSides()
    {
        // Регрессия: заголовок app не должен гасить действие администратора.
        var context = CreateContext(isMobileApp: true);
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.CancelledByBarber,
            cancelledByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, context.Notifications.Items.Count);
        Assert.Contains(
            context.Notifications.Items,
            notification => notification.Kind == TelegramNotificationKind.BookingCancelledByBarber
                            && notification.UserId == context.CustomerId);
        Assert.Contains(
            context.Notifications.Items,
            notification => notification.Kind == TelegramNotificationKind.BarberBookingCancelled
                            && notification.UserId == context.OwnerId);
    }

    [Fact]
    public async Task Status_CancelledByBarberOwnAction_EnqueuesCustomerOnly()
    {
        var context = CreateContext();
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.CancelledByBarber,
            cancelledByBarber: true,
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BookingCancelledByBarber, notification.Kind);
        Assert.Equal(context.CustomerId, notification.UserId);
    }

    [Fact]
    public async Task Status_RescheduledByBarber_EnqueuesCustomerOnlyWithTheNewStart()
    {
        var context = CreateContext();
        var booking = CreateBooking(context);
        var newStart = StartAt.AddHours(3);
        Assert.True(booking.Reschedule(newStart, newStart.AddMinutes(30)).IsSuccess);

        var result = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.RescheduledByBarber,
            cancelledByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BookingRescheduledByBarber, notification.Kind);
        Assert.Equal(newStart, notification.StartAt);
        Assert.Equal(context.CustomerId, notification.UserId);
    }

    [Fact]
    public async Task Status_RescheduledByCustomerFromWeb_EnqueuesCustomerOnly()
    {
        var context = CreateContext();
        var booking = CreateBooking(context);
        var newStart = StartAt.AddHours(3);
        Assert.True(booking.Reschedule(newStart, newStart.AddMinutes(30)).IsSuccess);

        var result = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.RescheduledByCustomer,
            cancelledByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BookingRescheduledByCustomer, notification.Kind);
        Assert.Equal(newStart, notification.StartAt);
    }

    [Fact]
    public async Task Status_RescheduledByCustomerFromApp_EnqueuesNothing()
    {
        var context = CreateContext(isMobileApp: true);
        var booking = CreateBooking(context);
        var newStart = StartAt.AddHours(3);
        Assert.True(booking.Reschedule(newStart, newStart.AddMinutes(30)).IsSuccess);

        var result = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.RescheduledByCustomer,
            cancelledByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, context.Source.GetSnapshotCalls);
        Assert.Equal(0, context.Notifications.AddCalls);
        Assert.Empty(context.Notifications.Items);
    }

    [Fact]
    public async Task Status_WhenOwnerIsTheCustomer_NotifiesCustomerOnly()
    {
        var ownerId = Guid.CreateVersion7();
        var context = CreateContext(customerId: ownerId, ownerId: ownerId);
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.CancelledByCustomer,
            cancelledByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BookingCancelledByCustomer, notification.Kind);
        Assert.Equal(ownerId, notification.UserId);
    }

    [Fact]
    public async Task Status_GuestCancelledByAdmin_NotifiesBarberOnly()
    {
        var context = CreateContext(isMobileApp: true);
        var booking = CreateGuestBooking(context);

        var result = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.CancelledByBarber,
            cancelledByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var notification = Assert.Single(context.Notifications.Items);
        Assert.Equal(TelegramNotificationKind.BarberBookingCancelled, notification.Kind);
        Assert.Equal(context.OwnerId, notification.UserId);
    }

    [Fact]
    public async Task Status_TwiceForTheSameStart_Deduplicates()
    {
        var context = CreateContext(barberLinked: false);
        var booking = CreateBooking(context);

        var first = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.Confirmed,
            cancelledByBarber: false,
            CancellationToken.None);
        var second = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.Confirmed,
            cancelledByBarber: false,
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Single(context.Notifications.Items);
        Assert.Equal(2, context.Notifications.AddCalls);
    }

    [Fact]
    public async Task Status_TwiceForDifferentStarts_CreatesTwoRows()
    {
        var context = CreateContext(barberLinked: false);
        var booking = CreateBooking(context);
        var firstStart = StartAt.AddHours(1);
        Assert.True(booking.Reschedule(firstStart, firstStart.AddMinutes(30)).IsSuccess);

        var first = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.RescheduledByBarber,
            cancelledByBarber: false,
            CancellationToken.None);

        var secondStart = StartAt.AddHours(2);
        Assert.True(booking.Reschedule(secondStart, secondStart.AddMinutes(30)).IsSuccess);

        var second = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.RescheduledByBarber,
            cancelledByBarber: false,
            CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(2, context.Notifications.Items.Count);
        Assert.Contains(context.Notifications.Items, row => row.StartAt == firstStart);
        Assert.Contains(context.Notifications.Items, row => row.StartAt == secondStart);
    }

    [Fact]
    public async Task Status_WhenChannelDisabled_DoesNothing()
    {
        var context = CreateContext(enabled: false);
        var booking = CreateBooking(context);

        var result = await context.Notifier.NotifyStatusAsync(
            booking,
            BookingStatusChange.Confirmed,
            cancelledByBarber: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, context.Source.GetSnapshotCalls);
        Assert.Equal(0, context.Notifications.AddCalls);
        Assert.Empty(context.Notifications.Items);
    }

    private static Booking CreateBooking(
        Context context,
        Guid? profileId = null)
        => Booking.Create(
            context.CustomerId,
            profileId ?? context.ProfileId,
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            StartAt,
            StartAt.AddMinutes(30),
            1500m,
            $"key-{Guid.NewGuid()}").Value;

    private static Booking CreateGuestBooking(Context context)
        => Booking.Create(
            userId: null,
            context.ProfileId,
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            StartAt,
            StartAt.AddMinutes(30),
            1500m,
            $"guest-key-{Guid.NewGuid()}",
            guestFirstName: "Гость",
            guestPhone: "+79990000000").Value;

    private static Context CreateContext(
        bool enabled = true,
        bool botConfigured = true,
        bool isMobileApp = false,
        bool clientLinked = true,
        bool barberLinked = true,
        Guid? customerId = null,
        Guid? ownerId = null)
    {
        var customer = customerId ?? Guid.CreateVersion7();
        var owner = ownerId ?? Guid.CreateVersion7();

        var profiles = new FakeBarberProfileRepository();
        var profile = BarberProfile.Create(
            owner,
            "Master Barber",
            5,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null).Value;
        profiles.Add(profile);

        var notifications = new FakeTelegramNotificationRepository();
        var source = new FakePushSourceRepository();
        var clientSettings = new FakeClientTelegramSettingsRepository();
        var barberSettings = new FakeBarberNotificationSettingsRepository();

        if (clientLinked)
        {
            var settings = ClientTelegramSettings.CreateDefault(customer).Value;
            Assert.True(settings.LinkTelegram(4242, StartAt).IsSuccess);
            clientSettings.Seed(settings);
        }

        if (barberLinked)
        {
            var settings = BarberNotificationSettings.CreateDefault(owner).Value;
            Assert.True(settings.LinkTelegram(5555, StartAt).IsSuccess);
            barberSettings.Seed(settings);
        }

        var options = new TelegramNotificationsOptions
        {
            Enabled = enabled,
            MaxAttempts = 5
        };
        var bot = new FakeTelegramBot(isConfigured: botConfigured);
        var surface = new FakeClientSurface { IsMobileApp = isMobileApp };
        var queue = new TelegramNotificationEnqueuer(
            source,
            notifications,
            clientSettings,
            barberSettings,
            options,
            bot);
        var notifier = new BookingTelegramNotifier(queue, options, bot, profiles, surface);

        return new Context(
            notifier,
            source,
            notifications,
            clientSettings,
            barberSettings,
            profiles,
            surface,
            customer,
            owner,
            profile.Id);
    }

    private sealed record Context(
        BookingTelegramNotifier Notifier,
        FakePushSourceRepository Source,
        FakeTelegramNotificationRepository Notifications,
        FakeClientTelegramSettingsRepository ClientSettings,
        FakeBarberNotificationSettingsRepository BarberSettings,
        FakeBarberProfileRepository Profiles,
        FakeClientSurface Surface,
        Guid CustomerId,
        Guid OwnerId,
        Guid ProfileId);
}
