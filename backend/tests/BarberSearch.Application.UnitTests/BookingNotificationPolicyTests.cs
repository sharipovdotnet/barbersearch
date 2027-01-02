using BarberSearch.Application.Notifications;
using BarberSearch.Domain.Push;
using BarberSearch.Domain.TelegramNotifications;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Общее правило перепроверки повода: Telegram-вид N отображается в тот же по номеру
/// push-вид, а мастерские виды 9–10 — единственные, чей получатель не клиент.
/// </summary>
public class BookingNotificationPolicyTests
{
    [Theory]
    [InlineData(TelegramNotificationKind.Reminder, PushNotificationKind.Reminder)]
    [InlineData(TelegramNotificationKind.BookingCreatedByCustomer, PushNotificationKind.BookingCreatedByCustomer)]
    [InlineData(TelegramNotificationKind.BookingCreatedByBarber, PushNotificationKind.BookingCreatedByBarber)]
    [InlineData(TelegramNotificationKind.BookingConfirmed, PushNotificationKind.BookingConfirmed)]
    [InlineData(TelegramNotificationKind.BookingCancelledByBarber, PushNotificationKind.BookingCancelledByBarber)]
    [InlineData(TelegramNotificationKind.BookingRescheduledByBarber, PushNotificationKind.BookingRescheduledByBarber)]
    [InlineData(TelegramNotificationKind.BookingCancelledByCustomer, PushNotificationKind.BookingCancelledByCustomer)]
    [InlineData(TelegramNotificationKind.BookingRescheduledByCustomer, PushNotificationKind.BookingRescheduledByCustomer)]
    [InlineData(TelegramNotificationKind.BarberBookingCreated, PushNotificationKind.BarberBookingCreated)]
    [InlineData(TelegramNotificationKind.BarberBookingCancelled, PushNotificationKind.BarberBookingCancelled)]
    public void ToPushKind_MapsEveryKindToTheSameNumberedPushKind(
        TelegramNotificationKind kind,
        PushNotificationKind expected)
    {
        Assert.Equal(expected, BookingNotificationPolicy.ToPushKind(kind));
        Assert.Equal((int)kind, (int)BookingNotificationPolicy.ToPushKind(kind));
    }

    [Theory]
    [InlineData(TelegramNotificationKind.Reminder, false)]
    [InlineData(TelegramNotificationKind.BookingCreatedByCustomer, false)]
    [InlineData(TelegramNotificationKind.BookingCreatedByBarber, false)]
    [InlineData(TelegramNotificationKind.BookingConfirmed, false)]
    [InlineData(TelegramNotificationKind.BookingCancelledByBarber, false)]
    [InlineData(TelegramNotificationKind.BookingRescheduledByBarber, false)]
    [InlineData(TelegramNotificationKind.BookingCancelledByCustomer, false)]
    [InlineData(TelegramNotificationKind.BookingRescheduledByCustomer, false)]
    [InlineData(TelegramNotificationKind.BarberBookingCreated, true)]
    [InlineData(TelegramNotificationKind.BarberBookingCancelled, true)]
    public void IsBarberKind_IsTrueOnlyForTheTwoMasterKinds(
        TelegramNotificationKind kind,
        bool expected)
    {
        Assert.Equal(expected, BookingNotificationPolicy.IsBarberKind(kind));
    }

    [Fact]
    public void ToPushKind_WithUndefinedKind_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => BookingNotificationPolicy.ToPushKind((TelegramNotificationKind)99));
    }
}
