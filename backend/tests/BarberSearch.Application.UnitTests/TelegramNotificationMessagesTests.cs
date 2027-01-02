using BarberSearch.Application.Notifications;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Domain.TelegramNotifications;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Русские тексты Telegram-уведомлений: точные строки всех десяти видов, деградация без
/// снимков, «сегодня/завтра/дата» по поясу салона, ссылки клиента и мастера, отсутствие ПДн.
/// </summary>
/// <remarks>
/// Клиентские тексты переиспользуют <c>PushMessages</c> байт в байт: заголовок «Через час…»
/// и тело «Мастер … · услуга · день в время». Мастерские виды 9–10 — те же push-тексты с
/// пустым именем клиента, поэтому заголовок «Новая запись»/«Запись отменена» без имени.
/// Тесты закрепляют точные строки, а не только наличие фрагментов.
/// </remarks>
public class TelegramNotificationMessagesTests
{
    private const string SalonTimeZone = "Asia/Yekaterinburg";

    private const string AccountUrl = "https://barber.example/account";

    private const string BarberUrl = "https://barber.example/barber";

    private static readonly DateTimeOffset Now = new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid UserId = Guid.CreateVersion7();

    private static readonly Guid BookingId = Guid.CreateVersion7();

    [Theory]
    [InlineData(TelegramNotificationKind.Reminder, "Через час: салон «Барбершоп»", false)]
    [InlineData(TelegramNotificationKind.BookingCreatedByCustomer, "Вы записались: салон «Барбершоп»", false)]
    [InlineData(TelegramNotificationKind.BookingCreatedByBarber, "Вас записали: салон «Барбершоп»", false)]
    [InlineData(TelegramNotificationKind.BookingConfirmed, "Ваша запись подтверждена: салон «Барбершоп»", false)]
    [InlineData(TelegramNotificationKind.BookingCancelledByBarber, "Ваша запись отменена: салон «Барбершоп»", false)]
    [InlineData(TelegramNotificationKind.BookingRescheduledByBarber, "Ваша запись перенесена: салон «Барбершоп»", false)]
    [InlineData(TelegramNotificationKind.BookingCancelledByCustomer, "Вы отменили запись: салон «Барбершоп»", false)]
    [InlineData(TelegramNotificationKind.BookingRescheduledByCustomer, "Вы перенесли запись: салон «Барбершоп»", false)]
    [InlineData(TelegramNotificationKind.BarberBookingCreated, "Новая запись", true)]
    [InlineData(TelegramNotificationKind.BarberBookingCancelled, "Запись отменена", true)]
    public void For_EveryKind_ReturnsTheExactText(
        TelegramNotificationKind kind,
        string expectedTitle,
        bool isBarberKind)
    {
        var notification = Create(kind);

        var text = TelegramNotificationMessages.For(notification, Now, AccountUrl, BarberUrl);

        var body = isBarberKind
            ? "Стрижка · сегодня в 17:30 · салон «Барбершоп»"
            : "Мастер Иван · Стрижка · сегодня в 17:30";
        var link = isBarberKind ? BarberUrl : AccountUrl;

        Assert.Equal(
            $"{expectedTitle}\n{body}\nОткрыть кабинет: {link}",
            text);
    }

    [Theory]
    [InlineData(TelegramNotificationKind.Reminder, "Через час — визит к мастеру", false)]
    [InlineData(TelegramNotificationKind.BookingCreatedByCustomer, "Вы записались к мастеру", false)]
    [InlineData(TelegramNotificationKind.BookingCreatedByBarber, "Вас записали к мастеру", false)]
    [InlineData(TelegramNotificationKind.BookingConfirmed, "Ваша запись подтверждена", false)]
    [InlineData(TelegramNotificationKind.BookingCancelledByBarber, "Ваша запись отменена", false)]
    [InlineData(TelegramNotificationKind.BookingRescheduledByBarber, "Ваша запись перенесена", false)]
    [InlineData(TelegramNotificationKind.BookingCancelledByCustomer, "Вы отменили запись", false)]
    [InlineData(TelegramNotificationKind.BookingRescheduledByCustomer, "Вы перенесли запись", false)]
    [InlineData(TelegramNotificationKind.BarberBookingCreated, "Новая запись", true)]
    [InlineData(TelegramNotificationKind.BarberBookingCancelled, "Запись отменена", true)]
    public void For_WithoutSalon_UsesTheDegradedTitle(
        TelegramNotificationKind kind,
        string expectedTitle,
        bool isBarberKind)
    {
        var notification = Create(kind, salonName: null);

        var text = TelegramNotificationMessages.For(notification, Now, AccountUrl, BarberUrl);

        var body = isBarberKind
            ? "Стрижка · сегодня в 17:30"
            : "Мастер Иван · Стрижка · сегодня в 17:30";
        var link = isBarberKind ? BarberUrl : AccountUrl;

        Assert.Equal(
            $"{expectedTitle}\n{body}\nОткрыть кабинет: {link}",
            text);
        Assert.DoesNotContain("null", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void For_CrossingSalonMidnight_UsesTomorrow()
    {
        var now = new DateTimeOffset(2026, 11, 15, 18, 30, 0, TimeSpan.Zero);
        var notification = Create(
            TelegramNotificationKind.Reminder,
            startAt: now.AddMinutes(30));

        var text = TelegramNotificationMessages.For(notification, now, AccountUrl, BarberUrl);

        Assert.Equal(
            "Через час: салон «Барбершоп»\n"
            + "Мастер Иван · Стрижка · завтра в 00:00\n"
            + $"Открыть кабинет: {AccountUrl}",
            text);
    }

    [Fact]
    public void For_WithUtcDateCrossedButSameSalonDay_UsesToday()
    {
        // 01:00 и 01:30 по Екатеринбургу — уже 16-е число по салону, но одни сутки.
        var now = new DateTimeOffset(2026, 11, 15, 20, 0, 0, TimeSpan.Zero);
        var notification = Create(
            TelegramNotificationKind.Reminder,
            startAt: now.AddMinutes(30));

        var text = TelegramNotificationMessages.For(notification, now, AccountUrl, BarberUrl);

        Assert.Contains("сегодня в 01:30", text, StringComparison.Ordinal);
    }

    [Fact]
    public void For_WithFarDate_UsesTheGenitiveMonth()
    {
        var startAt = new DateTimeOffset(2026, 12, 24, 9, 30, 0, TimeSpan.Zero);
        var notification = Create(
            TelegramNotificationKind.BookingConfirmed,
            startAt: startAt);

        var text = TelegramNotificationMessages.For(notification, Now, AccountUrl, BarberUrl);

        Assert.Equal(
            "Ваша запись подтверждена: салон «Барбершоп»\n"
            + "Мастер Иван · Стрижка · 24 декабря в 14:30\n"
            + $"Открыть кабинет: {AccountUrl}",
            text);
    }

    [Fact]
    public void For_WithUnknownTimeZone_FallsBackToUtc()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(
            TelegramNotificationKind.Reminder,
            startAt: now.AddMinutes(30),
            salonTimeZoneId: "Mars/Phobos");

        var text = TelegramNotificationMessages.For(notification, now, AccountUrl, BarberUrl);

        Assert.Contains(
            "Мастер Иван · Стрижка · сегодня в 14:30",
            text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void For_WithoutBarberAndService_OmitsThemWithoutNulls()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(
            TelegramNotificationKind.Reminder,
            startAt: now.AddMinutes(30),
            barberName: null,
            serviceName: null,
            salonTimeZoneId: "UTC");

        var text = TelegramNotificationMessages.For(notification, now, AccountUrl, BarberUrl);

        Assert.Contains("сегодня в 14:30", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Мастер", text, StringComparison.Ordinal);
        Assert.DoesNotContain("null", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void For_BarberKindWithoutServiceAndSalon_KeepsOnlyTheTime()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(
            TelegramNotificationKind.BarberBookingCreated,
            startAt: now.AddMinutes(30),
            salonName: null,
            barberName: null,
            serviceName: null,
            salonTimeZoneId: "UTC");

        var text = TelegramNotificationMessages.For(notification, now, AccountUrl, BarberUrl);

        Assert.Equal(
            "Новая запись\nсегодня в 14:30\nОткрыть кабинет: https://barber.example/barber",
            text);
        Assert.DoesNotContain("null", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void For_WithEmptyPublicUrl_UsesRelativeLinks()
    {
        var client = Create(TelegramNotificationKind.Reminder);
        var barber = Create(TelegramNotificationKind.BarberBookingCreated);
        var accountUrl = NotificationMessages.AccountUrl(null);
        var barberUrl = NotificationMessages.BarberUrl(null);

        var clientText = TelegramNotificationMessages.For(
            client,
            Now,
            accountUrl,
            barberUrl);
        var barberText = TelegramNotificationMessages.For(
            barber,
            Now,
            accountUrl,
            barberUrl);

        Assert.EndsWith(
            "\nОткрыть кабинет: /account",
            clientText,
            StringComparison.Ordinal);
        Assert.EndsWith(
            "\nОткрыть кабинет: /barber",
            barberText,
            StringComparison.Ordinal);
    }

    [Fact]
    public void AccountAndBarberUrls_TrimTheRootAndFallBackToRelativePaths()
    {
        Assert.Equal("/account", NotificationMessages.AccountUrl(null));
        Assert.Equal("/account", NotificationMessages.AccountUrl("   "));
        Assert.Equal("/barber", NotificationMessages.BarberUrl(null));
        Assert.Equal("/barber", NotificationMessages.BarberUrl("   "));
        Assert.Equal(
            "https://barber.example/account",
            NotificationMessages.AccountUrl(" https://barber.example/ "));
        Assert.Equal(
            "https://barber.example/barber",
            NotificationMessages.BarberUrl("https://barber.example/"));
    }

    [Fact]
    public void For_BarberKind_ContainsNoCustomerNameOrOtherPersonalData()
    {
        var notification = Create(TelegramNotificationKind.BarberBookingCreated);

        var text = TelegramNotificationMessages.For(notification, Now, AccountUrl, BarberUrl);

        Assert.StartsWith("Новая запись\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Анна Петрова", text, StringComparison.Ordinal);
        Assert.DoesNotContain("+7", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Клиент", text, StringComparison.Ordinal);
        Assert.DoesNotContain("заметка", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("причина", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void For_ClientKind_ContainsNoCustomerNameOrOtherPersonalData()
    {
        var notification = Create(TelegramNotificationKind.BookingCancelledByBarber);

        var text = TelegramNotificationMessages.For(notification, Now, AccountUrl, BarberUrl);

        Assert.Equal(
            "Ваша запись отменена: салон «Барбершоп»\n"
            + "Мастер Иван · Стрижка · сегодня в 17:30\n"
            + $"Открыть кабинет: {AccountUrl}",
            text);
        Assert.DoesNotContain("Анна Петрова", text, StringComparison.Ordinal);
        Assert.DoesNotContain("+7", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Клиент", text, StringComparison.Ordinal);
    }

    [Fact]
    public void For_WithNullNotification_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            TelegramNotificationMessages.For(null!, Now, AccountUrl, BarberUrl));
    }

    [Fact]
    public void For_WithBlankUrl_Throws()
    {
        var notification = Create(TelegramNotificationKind.Reminder);

        Assert.Throws<ArgumentException>(() =>
            TelegramNotificationMessages.For(notification, Now, "   ", BarberUrl));
        Assert.Throws<ArgumentException>(() =>
            TelegramNotificationMessages.For(notification, Now, AccountUrl, "   "));
    }

    private static TelegramNotification Create(
        TelegramNotificationKind kind,
        DateTimeOffset? startAt = null,
        string? salonName = "Барбершоп",
        string? barberName = "Иван",
        string? serviceName = "Стрижка",
        string? salonTimeZoneId = SalonTimeZone)
        => TelegramNotification.Create(
            kind,
            UserId,
            BookingId,
            startAt ?? Now.AddMinutes(30),
            salonName,
            barberName,
            serviceName,
            salonTimeZoneId).Value;
}
