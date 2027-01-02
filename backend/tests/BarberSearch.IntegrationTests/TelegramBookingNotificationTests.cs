using System.Net;
using System.Net.Http.Json;
using BarberSearch.Application.Notifications;
using BarberSearch.Contracts.Bookings.CancelBooking;
using BarberSearch.Contracts.Bookings.CreateBarberBooking;
using BarberSearch.Contracts.Bookings.CreateBooking;
using BarberSearch.Contracts.Bookings.RescheduleBooking;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.TelegramNotifications;
using BarberSearch.Domain.Users;
using BarberSearch.Domain.WorkingSchedules;
using BarberSearch.Infrastructure.Postgresql;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Telegram-события брони на реальной PostgreSQL через API: создание клиентом и мастером,
/// подтверждение, отмена и перенос всеми авторами, surface-gate приложения, self-booking
/// мастера, гость, идемпотентный повтор и отсутствие ПДн клиента в тексте мастера.
/// </summary>
/// <remarks>
/// Строка очереди читается из БД, а текст — из <see cref="ScriptedTelegramSender"/>. Для
/// сценариев отмены и переноса бронь сидируется напрямую через <see cref="TestData"/>:
/// в таблице не должно быть лишнего события создания. <see cref="TestApp"/> (staged-файл)
/// Telegram-воркер не ждёт, поэтому helper сам дожидается его стартового тика.
/// </remarks>
[Collection(IntegrationCollection.Name)]
public sealed class TelegramBookingNotificationTests
{
    private const string CustomerFirstName = "Пётр";
    private const string CustomerLastName = "Секретов";
    private const string CustomerPhone = "+7 999 000-11-22";
    private const string CustomerNote = "Секретная заметка клиента";
    private const string SurfaceHeader = "X-Client-Surface";

    private static readonly TimeZoneInfo SalonZone =
        TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private readonly PostgresFixture _database;

    public TelegramBookingNotificationTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task SelfBooking_FromWeb_DeliversCustomerAndBarberEventsWithoutPii()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Created Barber");
        var email = CustomerEmail("self-web");
        var customer = await app.CreateUserAsync(email);
        await notifications.SetCustomerProfileAsync(
            customer.Id,
            CustomerFirstName,
            CustomerLastName,
            CustomerPhone);
        await telegram.SeedClientSettingsAsync(customer.Id, chatId: 501);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 502);

        await app.AuthenticateAsync(email);
        var startAt = FutureStart(2);
        var bookingId = await CreateBookingAsync(app, barber, startAt, CustomerNote);

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(2, result.Sent);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(0, result.Failed);

        var customerRow = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(TelegramNotificationKind.BookingCreatedByCustomer, customerRow.Kind);
        Assert.Equal(bookingId, customerRow.BookingId);
        Assert.Equal(customer.Id, customerRow.UserId);
        Assert.Equal(startAt, customerRow.StartAt);
        Assert.Equal("Salon Telegram Created Barber", customerRow.SalonName);
        Assert.Equal("Telegram Created Barber", customerRow.BarberName);
        Assert.Equal("Haircut Telegram Created Barber", customerRow.ServiceName);
        Assert.Equal("Europe/Berlin", customerRow.SalonTimeZoneId);
        Assert.Equal(TelegramNotificationDelivery.Sent, customerRow.Delivery);

        var barberRow = Assert.Single(await telegram.GetNotificationsAsync(barber.User.Id));
        Assert.Equal(TelegramNotificationKind.BarberBookingCreated, barberRow.Kind);
        Assert.Equal(bookingId, barberRow.BookingId);
        Assert.Equal(barber.User.Id, barberRow.UserId);
        Assert.Equal(TelegramNotificationDelivery.Sent, barberRow.Delivery);

        Assert.Equal(2, sender.Messages.Count);

        var customerMessage = Assert.Single(sender.Messages, message => message.ChatId == 501);
        Assert.StartsWith(
            "Вы записались: салон «Salon Telegram Created Barber»\n",
            customerMessage.Text,
            StringComparison.Ordinal);
        Assert.StartsWith(
            "Мастер Telegram Created Barber · Haircut Telegram Created Barber · ",
            customerMessage.Text.Split('\n')[1],
            StringComparison.Ordinal);
        Assert.EndsWith(
            "\nОткрыть кабинет: /account",
            customerMessage.Text,
            StringComparison.Ordinal);
        AssertNoCustomerPersonalData(customerMessage.Text);

        var barberMessage = Assert.Single(sender.Messages, message => message.ChatId == 502);
        Assert.StartsWith("Новая запись\n", barberMessage.Text, StringComparison.Ordinal);
        Assert.StartsWith(
            "Haircut Telegram Created Barber · ",
            barberMessage.Text.Split('\n')[1],
            StringComparison.Ordinal);
        Assert.EndsWith(
            " · салон «Salon Telegram Created Barber»\nОткрыть кабинет: /barber",
            barberMessage.Text,
            StringComparison.Ordinal);
        AssertNoCustomerPersonalData(barberMessage.Text);
    }

    [Fact(Timeout = 180_000)]
    public async Task SelfBooking_FromApp_SkipsTheCustomerEventButNotifiesTheBarber()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Created App Barber");
        var email = CustomerEmail("self-app");
        var customer = await app.CreateUserAsync(email);
        await telegram.SeedClientSettingsAsync(customer.Id, chatId: 511);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 512);

        await app.AuthenticateAsync(email);
        app.Client.DefaultRequestHeaders.Add(SurfaceHeader, "app");
        await CreateBookingAsync(app, barber, FutureStart(2), CustomerNote);

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(1, result.Sent);
        Assert.Equal(0, result.Skipped);

        Assert.Empty(await telegram.GetNotificationsAsync(customer.Id));
        var barberRow = Assert.Single(await telegram.GetNotificationsAsync(barber.User.Id));
        Assert.Equal(TelegramNotificationKind.BarberBookingCreated, barberRow.Kind);
        Assert.Equal(TelegramNotificationDelivery.Sent, barberRow.Delivery);

        var barberMessage = Assert.Single(sender.Messages);
        Assert.Equal(512, barberMessage.ChatId);
        Assert.StartsWith("Новая запись\n", barberMessage.Text, StringComparison.Ordinal);
        AssertNoCustomerPersonalData(barberMessage.Text);
    }

    [Fact(Timeout = 180_000)]
    public async Task ManualBooking_ByBarber_CreatesOnlyTheCustomerEvent()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Manual Barber");
        await notifications.LinkBarberProfileAsync(barber);
        var customer = await app.CreateUserAsync(CustomerEmail("manual"));
        await telegram.SeedClientSettingsAsync(customer.Id, chatId: 521);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 522);

        await app.AuthenticateAsync(barber.User.Email.Value);
        using (var created = await app.Client.PostAsJsonAsync(
                   "api/barber/bookings",
                   new CreateBarberBookingRequest(
                       CustomerId: customer.Id,
                       GuestFirstName: null,
                       GuestLastName: null,
                       GuestPhone: null,
                       BarberServiceId: barber.Service.Id,
                       SalonId: barber.Salon.Id,
                       StartAt: FutureStart(2),
                       IdempotencyKey: $"telegram-manual-{Guid.NewGuid():N}",
                       CustomerNote: CustomerNote)))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(1, result.Sent);
        Assert.Equal(0, result.Skipped);

        var customerRow = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(TelegramNotificationKind.BookingCreatedByBarber, customerRow.Kind);
        Assert.Equal(TelegramNotificationDelivery.Sent, customerRow.Delivery);
        Assert.Empty(await telegram.GetNotificationsAsync(barber.User.Id));

        var message = Assert.Single(sender.Messages);
        Assert.Equal(521, message.ChatId);
        Assert.StartsWith(
            "Вас записали: салон «Salon Telegram Manual Barber»\n",
            message.Text,
            StringComparison.Ordinal);
        AssertNoCustomerPersonalData(message.Text);
    }

    [Fact(Timeout = 180_000)]
    public async Task Confirm_ThroughTheApi_EnqueuesTheCustomerConfirmation()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Confirm Barber");
        await notifications.LinkBarberProfileAsync(barber);
        var customer = await app.CreateUserAsync(CustomerEmail("confirm"));
        await telegram.SeedClientSettingsAsync(customer.Id, chatId: 531);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 532);
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddDays(2),
            BookingStatus.Pending);

        await app.AuthenticateAsync(barber.User.Email.Value);
        using (var confirmed = await app.Client.PostAsync(
                   $"api/bookings/{booking.Id}/confirmation",
                   content: null))
        {
            Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        }

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(1, result.Sent);
        Assert.Equal(0, result.Skipped);

        var customerRow = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(TelegramNotificationKind.BookingConfirmed, customerRow.Kind);
        Assert.Equal(booking.Id, customerRow.BookingId);
        Assert.Equal(TelegramNotificationDelivery.Sent, customerRow.Delivery);
        Assert.Empty(await telegram.GetNotificationsAsync(barber.User.Id));

        var message = Assert.Single(sender.Messages);
        Assert.Equal(531, message.ChatId);
        Assert.StartsWith(
            "Ваша запись подтверждена: салон «Salon Telegram Confirm Barber»\n",
            message.Text,
            StringComparison.Ordinal);
    }

    [Fact(Timeout = 180_000)]
    public async Task CustomerCancel_FromWeb_EnqueuesCustomerAndBarberCancellations()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Cancel Web Barber");
        var email = CustomerEmail("cancel-web");
        var customer = await app.CreateUserAsync(email);
        await notifications.SetCustomerProfileAsync(
            customer.Id,
            CustomerFirstName,
            CustomerLastName,
            CustomerPhone);
        await telegram.SeedClientSettingsAsync(customer.Id, chatId: 541);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 542);
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddDays(2),
            BookingStatus.Confirmed,
            customerNote: CustomerNote);

        await app.AuthenticateAsync(email);
        using (var cancelled = await app.Client.PostAsJsonAsync(
                   $"api/bookings/{booking.Id}/cancellation",
                   new CancelBookingRequest(null)))
        {
            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        }

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(2, result.Sent);
        Assert.Equal(0, result.Skipped);

        var customerRow = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(TelegramNotificationKind.BookingCancelledByCustomer, customerRow.Kind);
        Assert.Equal(TelegramNotificationDelivery.Sent, customerRow.Delivery);

        var barberRow = Assert.Single(await telegram.GetNotificationsAsync(barber.User.Id));
        Assert.Equal(TelegramNotificationKind.BarberBookingCancelled, barberRow.Kind);
        Assert.Equal(TelegramNotificationDelivery.Sent, barberRow.Delivery);

        var customerMessage = Assert.Single(sender.Messages, message => message.ChatId == 541);
        Assert.StartsWith(
            "Вы отменили запись: салон «Salon Telegram Cancel Web Barber»\n",
            customerMessage.Text,
            StringComparison.Ordinal);
        AssertNoCustomerPersonalData(customerMessage.Text);

        var barberMessage = Assert.Single(sender.Messages, message => message.ChatId == 542);
        Assert.StartsWith("Запись отменена\n", barberMessage.Text, StringComparison.Ordinal);
        AssertNoCustomerPersonalData(barberMessage.Text);
    }

    [Fact(Timeout = 180_000)]
    public async Task CustomerCancel_FromApp_NotifiesOnlyTheBarber()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Cancel App Barber");
        var email = CustomerEmail("cancel-app");
        var customer = await app.CreateUserAsync(email);
        await telegram.SeedClientSettingsAsync(customer.Id, chatId: 551);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 552);
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddDays(2),
            BookingStatus.Confirmed);

        await app.AuthenticateAsync(email);
        app.Client.DefaultRequestHeaders.Add(SurfaceHeader, "app");
        using (var cancelled = await app.Client.PostAsJsonAsync(
                   $"api/bookings/{booking.Id}/cancellation",
                   new CancelBookingRequest(null)))
        {
            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        }

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(1, result.Sent);
        Assert.Equal(0, result.Skipped);

        Assert.Empty(await telegram.GetNotificationsAsync(customer.Id));
        var barberRow = Assert.Single(await telegram.GetNotificationsAsync(barber.User.Id));
        Assert.Equal(TelegramNotificationKind.BarberBookingCancelled, barberRow.Kind);
        Assert.Equal(TelegramNotificationDelivery.Sent, barberRow.Delivery);

        var message = Assert.Single(sender.Messages);
        Assert.Equal(552, message.ChatId);
        Assert.StartsWith("Запись отменена\n", message.Text, StringComparison.Ordinal);
    }

    [Fact(Timeout = 180_000)]
    public async Task BarberCancel_ThroughTheApi_NotifiesOnlyTheCustomer()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Cancel Barber");
        await notifications.LinkBarberProfileAsync(barber);
        var customer = await app.CreateUserAsync(CustomerEmail("barber-cancel"));
        await telegram.SeedClientSettingsAsync(customer.Id, chatId: 561);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 562);
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddDays(2),
            BookingStatus.Confirmed);

        await app.AuthenticateAsync(barber.User.Email.Value);
        using (var cancelled = await app.Client.PostAsJsonAsync(
                   $"api/bookings/{booking.Id}/cancellation",
                   new CancelBookingRequest("Барбер заболел")))
        {
            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        }

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(1, result.Sent);
        Assert.Equal(0, result.Skipped);

        var customerRow = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(TelegramNotificationKind.BookingCancelledByBarber, customerRow.Kind);
        Assert.Equal(TelegramNotificationDelivery.Sent, customerRow.Delivery);
        Assert.Empty(await telegram.GetNotificationsAsync(barber.User.Id));

        var message = Assert.Single(sender.Messages);
        Assert.Equal(561, message.ChatId);
        Assert.StartsWith(
            "Ваша запись отменена: салон «Salon Telegram Cancel Barber»\n",
            message.Text,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Барбер заболел", message.Text, StringComparison.Ordinal);
    }

    [Fact(Timeout = 180_000)]
    public async Task AdminCancel_FromApp_NotifiesCustomerAndBarber()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Admin Cancel Barber");
        var customer = await app.CreateUserAsync(CustomerEmail("admin-cancel"));
        await telegram.SeedClientSettingsAsync(customer.Id, chatId: 571);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 572);
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            DateTimeOffset.UtcNow.AddDays(2),
            BookingStatus.Confirmed);

        var adminEmail = CustomerEmail("admin");
        await app.CreateUserAsync(adminEmail, UserRole.Admin);
        await app.AuthenticateAsync(adminEmail);
        app.Client.DefaultRequestHeaders.Add(SurfaceHeader, "app");
        using (var cancelled = await app.Client.PostAsJsonAsync(
                   $"api/bookings/{booking.Id}/cancellation",
                   new CancelBookingRequest(null)))
        {
            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        }

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(2, result.Sent);
        Assert.Equal(0, result.Skipped);

        var customerRow = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(TelegramNotificationKind.BookingCancelledByBarber, customerRow.Kind);
        var barberRow = Assert.Single(await telegram.GetNotificationsAsync(barber.User.Id));
        Assert.Equal(TelegramNotificationKind.BarberBookingCancelled, barberRow.Kind);

        Assert.Equal(2, sender.Messages.Count);
        Assert.StartsWith(
            "Ваша запись отменена: салон «Salon Telegram Admin Cancel Barber»\n",
            Assert.Single(sender.Messages, message => message.ChatId == 571).Text,
            StringComparison.Ordinal);
        Assert.StartsWith(
            "Запись отменена\n",
            Assert.Single(sender.Messages, message => message.ChatId == 572).Text,
            StringComparison.Ordinal);
    }

    [Fact(Timeout = 180_000)]
    public async Task CustomerReschedule_FromWeb_EnqueuesTheCustomerReschedule()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Reschedule Barber");
        await SeedWeekAsync(app, barber.Profile.Id);
        var email = CustomerEmail("reschedule-web");
        var customer = await app.CreateUserAsync(email);
        await telegram.SeedClientSettingsAsync(customer.Id, chatId: 581);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 582);

        var date = TodayInSalon().AddDays(2);
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            Local(date, 11),
            BookingStatus.Confirmed);

        await app.AuthenticateAsync(email);
        using (var rescheduled = await app.Client.PostAsJsonAsync(
                   $"api/bookings/{booking.Id}/reschedule",
                   new RescheduleBookingRequest(Local(date, 12))))
        {
            Assert.Equal(HttpStatusCode.NoContent, rescheduled.StatusCode);
        }

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(1, result.Sent);
        Assert.Equal(0, result.Skipped);

        var customerRow = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(TelegramNotificationKind.BookingRescheduledByCustomer, customerRow.Kind);
        Assert.Equal(Local(date, 12), customerRow.StartAt);
        Assert.Equal(TelegramNotificationDelivery.Sent, customerRow.Delivery);
        Assert.Empty(await telegram.GetNotificationsAsync(barber.User.Id));

        var message = Assert.Single(sender.Messages);
        Assert.Equal(581, message.ChatId);
        Assert.StartsWith(
            "Вы перенесли запись: салон «Salon Telegram Reschedule Barber»\n",
            message.Text,
            StringComparison.Ordinal);
    }

    [Fact(Timeout = 180_000)]
    public async Task CustomerReschedule_FromApp_EnqueuesNothing()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Reschedule App Barber");
        await SeedWeekAsync(app, barber.Profile.Id);
        var email = CustomerEmail("reschedule-app");
        var customer = await app.CreateUserAsync(email);
        await telegram.SeedClientSettingsAsync(customer.Id, chatId: 591);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 592);

        var date = TodayInSalon().AddDays(2);
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            Local(date, 11),
            BookingStatus.Confirmed);

        await app.AuthenticateAsync(email);
        app.Client.DefaultRequestHeaders.Add(SurfaceHeader, "app");
        using (var rescheduled = await app.Client.PostAsJsonAsync(
                   $"api/bookings/{booking.Id}/reschedule",
                   new RescheduleBookingRequest(Local(date, 12))))
        {
            Assert.Equal(HttpStatusCode.NoContent, rescheduled.StatusCode);
        }

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(0, result.Sent);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(0, result.Failed);
        Assert.Empty(await telegram.GetAllNotificationsAsync());
        Assert.Empty(sender.Messages);
    }

    [Fact(Timeout = 180_000)]
    public async Task BarberReschedule_ThroughTheApi_EnqueuesTheCustomerReschedule()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Reschedule Master Barber");
        await notifications.LinkBarberProfileAsync(barber);
        await SeedWeekAsync(app, barber.Profile.Id);
        var customer = await app.CreateUserAsync(CustomerEmail("reschedule-master"));
        await telegram.SeedClientSettingsAsync(customer.Id, chatId: 601);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 602);

        var date = TodayInSalon().AddDays(2);
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            Local(date, 11),
            BookingStatus.Confirmed);

        await app.AuthenticateAsync(barber.User.Email.Value);
        using (var rescheduled = await app.Client.PostAsJsonAsync(
                   $"api/bookings/{booking.Id}/reschedule",
                   new RescheduleBookingRequest(Local(date, 12))))
        {
            Assert.Equal(HttpStatusCode.NoContent, rescheduled.StatusCode);
        }

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(1, result.Sent);
        Assert.Equal(0, result.Skipped);

        var customerRow = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(TelegramNotificationKind.BookingRescheduledByBarber, customerRow.Kind);
        Assert.Equal(Local(date, 12), customerRow.StartAt);
        Assert.Empty(await telegram.GetNotificationsAsync(barber.User.Id));

        var message = Assert.Single(sender.Messages);
        Assert.Equal(601, message.ChatId);
        Assert.StartsWith(
            "Ваша запись перенесена: салон «Salon Telegram Reschedule Master Barber»\n",
            message.Text,
            StringComparison.Ordinal);
    }

    [Fact(Timeout = 180_000)]
    public async Task AdminReschedule_ThroughTheApi_EnqueuesTheCustomerReschedule()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Reschedule Admin Barber");
        await SeedWeekAsync(app, barber.Profile.Id);
        var customer = await app.CreateUserAsync(CustomerEmail("reschedule-admin"));
        await telegram.SeedClientSettingsAsync(customer.Id, chatId: 611);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 612);

        var date = TodayInSalon().AddDays(2);
        var booking = await data.CreateBookingAsync(
            barber,
            customer.Id,
            Local(date, 11),
            BookingStatus.Confirmed);

        var adminEmail = CustomerEmail("reschedule-admin-user");
        await app.CreateUserAsync(adminEmail, UserRole.Admin);
        await app.AuthenticateAsync(adminEmail);
        using (var rescheduled = await app.Client.PostAsJsonAsync(
                   $"api/bookings/{booking.Id}/reschedule",
                   new RescheduleBookingRequest(Local(date, 12))))
        {
            Assert.Equal(HttpStatusCode.NoContent, rescheduled.StatusCode);
        }

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(1, result.Sent);
        Assert.Equal(0, result.Skipped);

        var customerRow = Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Equal(TelegramNotificationKind.BookingRescheduledByBarber, customerRow.Kind);
        Assert.Equal(Local(date, 12), customerRow.StartAt);
        Assert.Empty(await telegram.GetNotificationsAsync(barber.User.Id));

        var message = Assert.Single(sender.Messages);
        Assert.Equal(611, message.ChatId);
        Assert.StartsWith(
            "Ваша запись перенесена: салон «Salon Telegram Reschedule Admin Barber»\n",
            message.Text,
            StringComparison.Ordinal);
    }

    [Fact(Timeout = 180_000)]
    public async Task SelfBookingByBarber_DoesNotNotifyTheOwnerAsBarber()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Self Barber");
        await telegram.SeedClientSettingsAsync(barber.User.Id, chatId: 701);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 702);

        await app.AuthenticateAsync(barber.User.Email.Value);
        await CreateBookingAsync(app, barber, FutureStart(2), CustomerNote);

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(1, result.Sent);
        Assert.Equal(0, result.Skipped);

        var row = Assert.Single(await telegram.GetNotificationsAsync(barber.User.Id));
        Assert.Equal(TelegramNotificationKind.BookingCreatedByCustomer, row.Kind);
        Assert.Equal(TelegramNotificationDelivery.Sent, row.Delivery);

        var message = Assert.Single(sender.Messages);
        Assert.Equal(701, message.ChatId);
        Assert.StartsWith(
            "Вы записались: салон «Salon Telegram Self Barber»\n",
            message.Text,
            StringComparison.Ordinal);
    }

    [Fact(Timeout = 180_000)]
    public async Task GuestBookingByBarber_EnqueuesNothing()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Guest Barber");
        await notifications.LinkBarberProfileAsync(barber);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 704);

        await app.AuthenticateAsync(barber.User.Email.Value);
        using (var created = await app.Client.PostAsJsonAsync(
                   "api/barber/bookings",
                   new CreateBarberBookingRequest(
                       CustomerId: null,
                       GuestFirstName: "Гость",
                       GuestLastName: null,
                       GuestPhone: "+79990000000",
                       BarberServiceId: barber.Service.Id,
                       SalonId: barber.Salon.Id,
                       StartAt: FutureStart(2),
                       IdempotencyKey: $"telegram-guest-{Guid.NewGuid():N}",
                       CustomerNote: null)))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(0, result.Sent);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(0, result.Failed);
        Assert.Empty(await telegram.GetAllNotificationsAsync());
        Assert.Empty(sender.Messages);
    }

    [Fact(Timeout = 180_000)]
    public async Task RepeatedBookingCreation_EnqueuesTelegramEventsOnce()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender);
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Repeat Barber");
        var email = CustomerEmail("repeat");
        var customer = await app.CreateUserAsync(email);
        await telegram.SeedClientSettingsAsync(customer.Id, chatId: 705);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 706);

        await app.AuthenticateAsync(email);
        var startAt = FutureStart(2);
        var key = $"telegram-repeat-{Guid.NewGuid():N}";
        var first = await CreateBookingAsync(app, barber, startAt, CustomerNote, key);
        var second = await CreateBookingAsync(app, barber, startAt, CustomerNote, key);

        Assert.Equal(first, second);

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(2, result.Sent);
        Assert.Single(await telegram.GetNotificationsAsync(customer.Id));
        Assert.Single(await telegram.GetNotificationsAsync(barber.User.Id));
    }

    [Fact(Timeout = 180_000)]
    public async Task SelfBooking_WhenTheChannelIsDisabled_EnqueuesNothing()
    {
        var sender = new ScriptedTelegramSender();
        await using var app = await StartTelegramAsync(sender, TelegramDisabled());
        var data = new TestData(app);
        var notifications = new NotificationTestData(app);
        var telegram = new TelegramIntegrationTestData(app);

        var barber = await data.CreateBookableBarberAsync("Telegram Disabled Barber");
        var email = CustomerEmail("disabled");
        var customer = await app.CreateUserAsync(email);
        await telegram.SeedClientSettingsAsync(customer.Id, chatId: 711);
        await notifications.SeedSettingsAsync(barber.User.Id, chatId: 712);

        await app.AuthenticateAsync(email);
        await CreateBookingAsync(app, barber, FutureStart(2), CustomerNote);

        var result = await telegram.RunTickAsync();

        Assert.Equal(0, result.Created);
        Assert.Equal(0, result.Sent);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(0, result.Failed);
        Assert.Empty(await telegram.GetAllNotificationsAsync());
        Assert.Empty(sender.Messages);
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

    private static void AssertNoCustomerPersonalData(string text)
    {
        Assert.DoesNotContain(CustomerFirstName, text, StringComparison.Ordinal);
        Assert.DoesNotContain(CustomerLastName, text, StringComparison.Ordinal);
        Assert.DoesNotContain(CustomerPhone, text, StringComparison.Ordinal);
        Assert.DoesNotContain(CustomerNote, text, StringComparison.Ordinal);
    }

    private static string CustomerEmail(string scenario)
        => $"telegram-booking-{scenario}-{Guid.NewGuid():N}@barbersearch.test";

    /// <summary>
    /// Фиксированный час в будущем: сервер строит слоты в поясе салона (Europe/Berlin), и
    /// произвольное время суток могло бы не совпасть с сеткой или выйти за 23:59.
    /// </summary>
    private static DateTimeOffset FutureStart(int days)
        => DateTimeOffset.UtcNow.Date.AddDays(days).AddHours(10);

    private static async Task<Guid> CreateBookingAsync(
        TestApp app,
        SeededBarber barber,
        DateTimeOffset startAt,
        string? note,
        string? key = null)
    {
        using var response = await app.Client.PostAsJsonAsync(
            "api/bookings",
            new CreateBookingRequest(
                barber.Profile.Id,
                barber.Service.Id,
                barber.Salon.Id,
                startAt,
                key ?? $"telegram-booking-{Guid.NewGuid():N}",
                note));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<CreatedResourceResponse>();
        Assert.NotNull(body);

        return body.Id;
    }

    /// <summary>
    /// Местное время салона (Europe/Berlin) как момент UTC.
    /// </summary>
    private static DateTimeOffset Local(DateOnly date, int hour, int minute = 0)
    {
        var unspecified = date.ToDateTime(new TimeOnly(hour, minute));

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(unspecified, SalonZone));
    }

    private static DateOnly TodayInSalon()
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, SalonZone).DateTime);

    /// <summary>
    /// Рабочая неделя барбера 10:00–18:00: без неё перенос не находит легального слота.
    /// </summary>
    private static async Task SeedWeekAsync(TestApp app, Guid barberProfileId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var link = await db.BarberSalons
            .Include(barberSalon => barberSalon.WorkingSchedules)
            .FirstAsync(barberSalon => barberSalon.BarberProfileId == barberProfileId);

        // CreateBookableBarberAsync уже задаёт круглосуточную неделю; замена, а не добавление,
        // иначе домен отклонит второй день недели как дубликат.
        var days = Enum.GetValues<DayOfWeek>()
            .Select(day => new WorkingDaySchedule(
                day,
                IsDayOff: false,
                new TimeOnly(10, 0),
                new TimeOnly(18, 0)))
            .ToList();

        Require(link.ReplaceWorkingSchedules(days));
        await db.SaveChangesAsync();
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

    private static void Require(UnitResult<Failure> result)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException(
                $"Seeding failed: {string.Join("; ", result.Error.Errors.Select(error => $"{error.Code}: {error.Message}"))}");
        }
    }
}
