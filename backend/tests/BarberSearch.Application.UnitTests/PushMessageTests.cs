using BarberSearch.Application.Push;
using BarberSearch.Domain.Push;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Русский текст push-уведомления: точные строки напоминания, событий создания и событий
/// статуса, слово «сегодня»/«завтра» по поясу салона и деградация при отсутствующих снимках.
/// </summary>
/// <remarks>
/// Текст — часть наблюдаемого поведения, поэтому проверяется байт в байт. Часовой пояс
/// салона — Asia/Yekaterinburg (UTC+5): полночь по UTC и по салону различаются, и тест
/// с пересечением суток ловит ошибку «слово считается по серверу».
/// </remarks>
public class PushMessageTests
{
    private const string SalonTimeZone = "Asia/Yekaterinburg";

    private static readonly Guid UserId = Guid.CreateVersion7();

    private static readonly Guid BookingId = Guid.CreateVersion7();

    [Fact]
    public void Reminder_WithAllSnapshots_ReturnsTheExactRussianText()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(now.AddMinutes(30), "Барбершоп", "Иван", "Стрижка", SalonTimeZone);

        var message = PushMessages.Reminder(notification, now);

        Assert.Equal("Через час: салон «Барбершоп»", message.Title);
        Assert.Equal("Мастер Иван · Стрижка · сегодня в 17:30", message.Body);
        Assert.Equal(BookingId, message.BookingId);
    }

    [Fact]
    public void Reminder_CrossingSalonMidnight_UsesTomorrow()
    {
        // 23:30 в Екатеринбурге; визит через полчаса — уже следующие локальные сутки.
        var now = new DateTimeOffset(2026, 11, 15, 18, 30, 0, TimeSpan.Zero);
        var notification = Create(now.AddMinutes(30), "Барбершоп", "Иван", "Стрижка", SalonTimeZone);

        var message = PushMessages.Reminder(notification, now);

        Assert.Equal("Мастер Иван · Стрижка · завтра в 00:00", message.Body);
    }

    [Fact]
    public void Reminder_WithUtcDateCrossedButSameSalonDay_UsesToday()
    {
        // 01:00 и 01:30 по Екатеринбургу — уже 16-е число по салону, но одни сутки.
        var now = new DateTimeOffset(2026, 11, 15, 20, 0, 0, TimeSpan.Zero);
        var notification = Create(now.AddMinutes(30), "Барбершоп", "Иван", "Стрижка", SalonTimeZone);

        var message = PushMessages.Reminder(notification, now);

        Assert.Equal("Мастер Иван · Стрижка · сегодня в 01:30", message.Body);
    }

    [Fact]
    public void Reminder_WithoutSalon_UsesTheDegradedTitle()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(now.AddMinutes(30), null, "Иван", "Стрижка", SalonTimeZone);

        var message = PushMessages.Reminder(notification, now);

        Assert.Equal("Через час — визит к мастеру", message.Title);
    }

    [Fact]
    public void Reminder_WithoutBarberAndService_OmitsThemWithoutNulls()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(now.AddMinutes(30), "Барбершоп", null, null, "UTC");

        var message = PushMessages.Reminder(notification, now);

        Assert.Equal("Через час: салон «Барбершоп»", message.Title);
        Assert.Equal("сегодня в 14:30", message.Body);
        Assert.DoesNotContain("null", message.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Reminder_WithoutService_KeepsMasterAndTime()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(now.AddMinutes(30), "Барбершоп", "Иван", null, "UTC");

        var message = PushMessages.Reminder(notification, now);

        Assert.Equal("Мастер Иван · сегодня в 14:30", message.Body);
    }

    [Fact]
    public void Reminder_WithUnknownTimeZone_FallsBackToUtc()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            "Mars/Phobos");

        var message = PushMessages.Reminder(notification, now);

        Assert.Equal("Мастер Иван · Стрижка · сегодня в 14:30", message.Body);
    }

    [Fact]
    public void Reminder_WithoutAnySnapshot_StillHasTimeAndDegradedTitle()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(now.AddMinutes(30), null, null, null, null);

        var message = PushMessages.Reminder(notification, now);

        Assert.Equal("Через час — визит к мастеру", message.Title);
        Assert.Equal("сегодня в 14:30", message.Body);
    }

    [Fact]
    public void Reminder_ContainsNoCustomerPersonalData()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(now.AddMinutes(30), "Барбершоп", "Иван", "Стрижка", SalonTimeZone);

        var message = PushMessages.Reminder(notification, now);

        // Домен и текст не принимают ни имени, ни телефона, ни заметки клиента (152-ФЗ):
        // проверяем, что в сообщении нет ни одного из этих значений по построению.
        Assert.Equal(
            "Через час: салон «Барбершоп» | Мастер Иван · Стрижка · сегодня в 17:30",
            $"{message.Title} | {message.Body}");
        Assert.DoesNotContain("+7", message.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Клиент", message.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void For_WithReminderKind_ReturnsTheSameReminderMessage()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(now.AddMinutes(30), "Барбершоп", "Иван", "Стрижка", SalonTimeZone);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Через час: салон «Барбершоп»", message.Title);
        Assert.Equal("Мастер Иван · Стрижка · сегодня в 17:30", message.Body);
        Assert.Equal(PushMessage.REMINDER_TYPE, message.Type);
    }

    [Fact]
    public void CreatedByCustomer_WithAllSnapshots_ReturnsTheExactRussianText()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingCreatedByCustomer);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Вы записались: салон «Барбершоп»", message.Title);
        Assert.Equal("Мастер Иван · Стрижка · сегодня в 17:30", message.Body);
        Assert.Equal(PushMessage.BOOKING_CREATED_TYPE, message.Type);
        Assert.Equal(BookingId, message.BookingId);
    }

    [Fact]
    public void CreatedByBarber_WithAllSnapshots_ReturnsTheExactRussianText()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingCreatedByBarber);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Вас записали: салон «Барбершоп»", message.Title);
        Assert.Equal("Мастер Иван · Стрижка · сегодня в 17:30", message.Body);
        Assert.Equal(PushMessage.BOOKING_CREATED_TYPE, message.Type);
    }

    [Fact]
    public void CreatedByCustomer_WithoutSalon_UsesTheDegradedTitle()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            null,
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingCreatedByCustomer);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Вы записались к мастеру", message.Title);
    }

    [Fact]
    public void CreatedByBarber_WithoutSalon_UsesTheDegradedTitle()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "   ",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingCreatedByBarber);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Вас записали к мастеру", message.Title);
    }

    [Fact]
    public void CreatedByCustomer_WithTomorrowSalonDate_UsesTomorrow()
    {
        // 18:30 UTC 15 ноября — это 23:30 по Екатеринбургу; визит через полчаса приходится
        // на 00:00 16 ноября по локальной дате салона, то есть «завтра».
        var now = new DateTimeOffset(2026, 11, 15, 18, 30, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingCreatedByCustomer);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Мастер Иван · Стрижка · завтра в 00:00", message.Body);
    }

    [Fact]
    public void CreatedByCustomer_WithFarDate_UsesTheGenitiveMonth()
    {
        // Горизонт записи — 30 дней, поэтому событие создания приходит и за месяц:
        // «24 ноября» в родительном падеже, без года.
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var startAt = new DateTimeOffset(2026, 12, 24, 9, 30, 0, TimeSpan.Zero);
        var notification = Create(
            startAt,
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingCreatedByCustomer);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Мастер Иван · Стрижка · 24 декабря в 14:30", message.Body);
    }

    [Fact]
    public void CreatedByCustomer_WithoutBarberAndService_OmitsThemWithoutNulls()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            null,
            null,
            "UTC",
            PushNotificationKind.BookingCreatedByCustomer);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Вы записались: салон «Барбершоп»", message.Title);
        Assert.Equal("сегодня в 14:30", message.Body);
        Assert.DoesNotContain("null", message.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CreatedByCustomer_WithoutService_KeepsMasterAndTime()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            null,
            "UTC",
            PushNotificationKind.BookingCreatedByCustomer);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Мастер Иван · сегодня в 14:30", message.Body);
    }

    [Fact]
    public void CreatedByCustomer_WithUnknownTimeZone_FallsBackToUtc()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            "Mars/Phobos",
            PushNotificationKind.BookingCreatedByCustomer);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Мастер Иван · Стрижка · сегодня в 14:30", message.Body);
    }

    [Fact]
    public void CreatedByCustomer_ContainsNoCustomerPersonalData()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingCreatedByCustomer);

        var message = PushMessages.For(notification, now);

        // Домен и текст не принимают ни имени, ни телефона, ни заметки клиента (152-ФЗ).
        Assert.Equal(
            "Вы записались: салон «Барбершоп» | Мастер Иван · Стрижка · сегодня в 17:30",
            $"{message.Title} | {message.Body}");
        Assert.DoesNotContain("+7", message.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Клиент", message.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Confirmed_WithAllSnapshots_ReturnsTheExactRussianText()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingConfirmed);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Ваша запись подтверждена: салон «Барбершоп»", message.Title);
        Assert.Equal("Мастер Иван · Стрижка · сегодня в 17:30", message.Body);
        Assert.Equal(PushMessage.BOOKING_CONFIRMED_TYPE, message.Type);
        Assert.Equal(BookingId, message.BookingId);
    }

    [Fact]
    public void Confirmed_WithoutSalon_UsesTheDegradedTitle()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            null,
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingConfirmed);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Ваша запись подтверждена", message.Title);
        Assert.Equal(PushMessage.BOOKING_CONFIRMED_TYPE, message.Type);
    }

    [Fact]
    public void Cancelled_WithAllSnapshots_ReturnsTheExactRussianText()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingCancelledByBarber);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Ваша запись отменена: салон «Барбершоп»", message.Title);
        Assert.Equal("Мастер Иван · Стрижка · сегодня в 17:30", message.Body);
        Assert.Equal(PushMessage.BOOKING_CANCELLED_TYPE, message.Type);
    }

    [Fact]
    public void Cancelled_WithoutSalon_UsesTheDegradedTitle()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "   ",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingCancelledByBarber);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Ваша запись отменена", message.Title);
        Assert.Equal(PushMessage.BOOKING_CANCELLED_TYPE, message.Type);
    }

    [Fact]
    public void Rescheduled_WithAllSnapshots_ReturnsTheExactRussianText()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingRescheduledByBarber);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Ваша запись перенесена: салон «Барбершоп»", message.Title);
        Assert.Equal("Мастер Иван · Стрижка · сегодня в 17:30", message.Body);
        Assert.Equal(PushMessage.BOOKING_RESCHEDULED_TYPE, message.Type);
    }

    [Fact]
    public void Rescheduled_WithoutSalon_UsesTheDegradedTitle()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            null,
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingRescheduledByBarber);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Ваша запись перенесена", message.Title);
        Assert.Equal(PushMessage.BOOKING_RESCHEDULED_TYPE, message.Type);
    }

    [Fact]
    public void Rescheduled_WithFarDate_UsesTheGenitiveMonth()
    {
        // Горизонт записи — 30 дней: событие статуса приходит и за месяц до визита.
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var startAt = new DateTimeOffset(2026, 12, 24, 9, 30, 0, TimeSpan.Zero);
        var notification = Create(
            startAt,
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingRescheduledByBarber);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Мастер Иван · Стрижка · 24 декабря в 14:30", message.Body);
    }

    [Fact]
    public void StatusEvents_WithoutBarberAndService_KeepOnlyTheDayAndTime()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            null,
            null,
            "UTC",
            PushNotificationKind.BookingConfirmed);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Ваша запись подтверждена: салон «Барбершоп»", message.Title);
        Assert.Equal("сегодня в 14:30", message.Body);
        Assert.DoesNotContain("null", message.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StatusEvents_WithUnknownTimeZone_FallBackToUtc()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            "Mars/Phobos",
            PushNotificationKind.BookingCancelledByBarber);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Мастер Иван · Стрижка · сегодня в 14:30", message.Body);
    }

    [Fact]
    public void CustomerCancelled_WithAllSnapshots_ReturnsTheExactRussianText()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingCancelledByCustomer);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Вы отменили запись: салон «Барбершоп»", message.Title);
        Assert.Equal("Мастер Иван · Стрижка · сегодня в 17:30", message.Body);
        Assert.Equal(PushMessage.BOOKING_CANCELLED_BY_CUSTOMER_TYPE, message.Type);
    }

    [Fact]
    public void CustomerCancelled_WithoutSalon_UsesTheDegradedTitle()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            null,
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingCancelledByCustomer);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Вы отменили запись", message.Title);
        Assert.Equal(PushMessage.BOOKING_CANCELLED_BY_CUSTOMER_TYPE, message.Type);
    }

    [Fact]
    public void CustomerRescheduled_WithAllSnapshots_ReturnsTheExactRussianText()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingRescheduledByCustomer);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Вы перенесли запись: салон «Барбершоп»", message.Title);
        Assert.Equal("Мастер Иван · Стрижка · сегодня в 17:30", message.Body);
        Assert.Equal(PushMessage.BOOKING_RESCHEDULED_BY_CUSTOMER_TYPE, message.Type);
    }

    [Fact]
    public void CustomerRescheduled_WithoutSalon_UsesTheDegradedTitle()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "   ",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BookingRescheduledByCustomer);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Вы перенесли запись", message.Title);
        Assert.Equal(PushMessage.BOOKING_RESCHEDULED_BY_CUSTOMER_TYPE, message.Type);
    }

    [Fact]
    public void BarberCreated_WithNameServiceAndSalon_ReturnsTheExactRussianText()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BarberBookingCreated,
            "Анна Петрова");

        var message = PushMessages.For(notification, now);

        Assert.Equal("Новая запись: Анна Петрова", message.Title);
        Assert.Equal("Стрижка · сегодня в 17:30 · салон «Барбершоп»", message.Body);
        Assert.Equal(PushMessage.BARBER_BOOKING_CREATED_TYPE, message.Type);
        Assert.Equal("barber.booking.created", message.Type);
        Assert.Equal(BookingId, message.BookingId);
    }

    [Fact]
    public void BarberCreated_WithoutName_UsesTheDegradedTitle()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BarberBookingCreated);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Новая запись", message.Title);
        Assert.Equal("Стрижка · сегодня в 17:30 · салон «Барбершоп»", message.Body);
    }

    [Fact]
    public void BarberCreated_WithoutServiceAndSalon_KeepsDayAndTime()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            null,
            "Иван",
            null,
            "UTC",
            PushNotificationKind.BarberBookingCreated,
            "Анна Петрова");

        var message = PushMessages.For(notification, now);

        Assert.Equal("Новая запись: Анна Петрова", message.Title);
        Assert.Equal("сегодня в 14:30", message.Body);
        Assert.DoesNotContain("null", message.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BarberCreated_WithTomorrowSalonDate_UsesTomorrow()
    {
        // 18:30 UTC 15 ноября — это 23:30 по Екатеринбургу; визит через полчаса приходится
        // на 00:00 16 ноября по локальной дате салона, то есть «завтра».
        var now = new DateTimeOffset(2026, 11, 15, 18, 30, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BarberBookingCreated,
            "Анна Петрова");

        var message = PushMessages.For(notification, now);

        Assert.Equal("Новая запись: Анна Петрова", message.Title);
        Assert.Equal("Стрижка · завтра в 00:00 · салон «Барбершоп»", message.Body);
    }

    [Fact]
    public void BarberCreated_WithFarDate_UsesTheGenitiveMonth()
    {
        // Горизонт записи — 30 дней, поэтому событие создания приходит и за месяц:
        // «24 декабря» в родительном падеже, без года.
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var startAt = new DateTimeOffset(2026, 12, 24, 9, 30, 0, TimeSpan.Zero);
        var notification = Create(
            startAt,
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BarberBookingCreated,
            "Анна Петрова");

        var message = PushMessages.For(notification, now);

        Assert.Equal("Стрижка · 24 декабря в 14:30 · салон «Барбершоп»", message.Body);
    }

    [Fact]
    public void BarberCreated_WithUnknownTimeZone_FallsBackToUtc()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            "Mars/Phobos",
            PushNotificationKind.BarberBookingCreated,
            "Анна Петрова");

        var message = PushMessages.For(notification, now);

        Assert.Equal("Стрижка · сегодня в 14:30 · салон «Барбершоп»", message.Body);
    }

    [Fact]
    public void BarberCancelled_WithNameServiceAndSalon_ReturnsTheExactRussianText()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BarberBookingCancelled,
            "Анна Петрова");

        var message = PushMessages.For(notification, now);

        Assert.Equal("Запись отменена: Анна Петрова", message.Title);
        Assert.Equal("Стрижка · сегодня в 17:30 · салон «Барбершоп»", message.Body);
        Assert.Equal(PushMessage.BARBER_BOOKING_CANCELLED_TYPE, message.Type);
        Assert.Equal("barber.booking.cancelled", message.Type);
        Assert.Equal(BookingId, message.BookingId);
    }

    [Fact]
    public void BarberCancelled_WithoutName_UsesTheDegradedTitle()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BarberBookingCancelled);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Запись отменена", message.Title);
        Assert.Equal("Стрижка · сегодня в 17:30 · салон «Барбершоп»", message.Body);
    }

    [Fact]
    public void BarberCancelled_WithoutServiceAndSalon_KeepsDayAndTime()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            null,
            "Иван",
            null,
            "UTC",
            PushNotificationKind.BarberBookingCancelled,
            "Анна Петрова");

        var message = PushMessages.For(notification, now);

        Assert.Equal("Запись отменена: Анна Петрова", message.Title);
        Assert.Equal("сегодня в 14:30", message.Body);
        Assert.DoesNotContain("null", message.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BarberCancelled_WithTomorrowSalonDate_UsesTomorrow()
    {
        // 18:30 UTC 15 ноября — это 23:30 по Екатеринбургу; визит через полчаса приходится
        // на 00:00 16 ноября по локальной дате салона, то есть «завтра».
        var now = new DateTimeOffset(2026, 11, 15, 18, 30, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BarberBookingCancelled,
            "Анна Петрова");

        var message = PushMessages.For(notification, now);

        Assert.Equal("Запись отменена: Анна Петрова", message.Title);
        Assert.Equal("Стрижка · завтра в 00:00 · салон «Барбершоп»", message.Body);
    }

    [Fact]
    public void BarberCancelled_WithFarDate_UsesTheGenitiveMonth()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var startAt = new DateTimeOffset(2026, 12, 24, 9, 30, 0, TimeSpan.Zero);
        var notification = Create(
            startAt,
            "Барбершоп",
            "Иван",
            "Стрижка",
            SalonTimeZone,
            PushNotificationKind.BarberBookingCancelled,
            "Анна Петрова");

        var message = PushMessages.For(notification, now);

        Assert.Equal("Стрижка · 24 декабря в 14:30 · салон «Барбершоп»", message.Body);
    }

    [Fact]
    public void BarberCancelled_WithUnknownTimeZone_FallsBackToUtc()
    {
        var now = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero);
        var notification = Create(
            now.AddMinutes(30),
            "Барбершоп",
            "Иван",
            "Стрижка",
            "Mars/Phobos",
            PushNotificationKind.BarberBookingCancelled,
            "Анна Петрова");

        var message = PushMessages.For(notification, now);

        Assert.Equal("Стрижка · сегодня в 14:30 · салон «Барбершоп»", message.Body);
    }

    [Fact]
    public void ApprovedBarberRequest_ReturnsTheExactRussianTextAndType()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = CreateBarberRequestNotification(
            PushNotificationKind.BarberRequestApproved);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Заявка на мастера одобрена", message.Title);
        Assert.Equal(
            "Профиль мастера открыт. Войдите снова, чтобы начать работу.",
            message.Body);
        Assert.Equal(PushMessage.BARBER_REQUEST_APPROVED_TYPE, message.Type);
        Assert.Null(message.BookingId);
    }

    [Fact]
    public void RejectedBarberRequest_ReturnsTheExactRussianTextAndType()
    {
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var notification = CreateBarberRequestNotification(
            PushNotificationKind.BarberRequestRejected);

        var message = PushMessages.For(notification, now);

        Assert.Equal("Заявка на мастера отклонена", message.Title);
        Assert.Equal(
            "Причину можно посмотреть в разделе «Стать мастером».",
            message.Body);
        Assert.Equal(PushMessage.BARBER_REQUEST_REJECTED_TYPE, message.Type);
        Assert.Null(message.BookingId);
    }

    [Theory]
    [InlineData(PushNotificationKind.BarberRequestApproved)]
    [InlineData(PushNotificationKind.BarberRequestRejected)]
    public void BarberRequestDecision_ContainsNoApplicantPersonalData(PushNotificationKind kind)
    {
        // В уведомлении нет ни имени, ни города, ни «о себе», ни причины отказа: текст
        // универсален, а данные заявки остаются в кабинете (152-ФЗ).
        var notification = CreateBarberRequestNotification(kind);

        var message = PushMessages.For(
            notification,
            new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero));

        Assert.DoesNotContain("Алексей", message.Title, StringComparison.Ordinal);
        Assert.DoesNotContain("Алексей", message.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Москва", message.Title, StringComparison.Ordinal);
        Assert.DoesNotContain("Москва", message.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("null", message.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BarberRequestDataTypes_AreStableForTheMobileClient()
    {
        // Тип в data — единственный признак повода для приложения; менять его без
        // одновременного изменения мобильного обработчика нельзя.
        Assert.Equal("barberRequest.approved", PushMessage.BARBER_REQUEST_APPROVED_TYPE);
        Assert.Equal("barberRequest.rejected", PushMessage.BARBER_REQUEST_REJECTED_TYPE);
    }

    private static PushNotification CreateBarberRequestNotification(PushNotificationKind kind)
        => PushNotification.CreateForBarberRequest(
            kind,
            UserId,
            Guid.CreateVersion7()).Value;

    private static PushNotification Create(
        DateTimeOffset startAt,
        string? salonName,
        string? barberName,
        string? serviceName,
        string? salonTimeZoneId,
        PushNotificationKind kind = PushNotificationKind.Reminder,
        string? customerName = null)
        => PushNotification.Create(
            kind,
            UserId,
            BookingId,
            startAt,
            salonName,
            barberName,
            serviceName,
            salonTimeZoneId,
            customerName).Value;
}
