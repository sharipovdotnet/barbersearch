using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfileSalons;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.BarberSalons.ReplaceWorkingSchedules;
using BarberSearch.Contracts.Bookings.CreateBooking;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Salons.CreateSalon;
using BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;
using BarberSearch.Domain.Salons;
using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Часы работы салона как рамка для графика мастера на реальной PostgreSQL: чтение и запись
/// недельного шаблона, список мастеров, чьи графики вылезли за новую рамку, <c>409</c> на
/// записи графика за рамкой, подрезка слотов по закрытию салона и обратная совместимость
/// салонов без часов.
/// </summary>
/// <remarks>
/// Даты считаются от текущего момента в поясе салона (Europe/Berlin), а не заданы литералами:
/// сценарии не должны ломаться на горизонте брони и не зависеть от дня прогона. Каждый тест
/// поднимает собственный хост и чистит базу через <see cref="PostgresFixture"/>, поэтому
/// порядок выполнения роли не играет.
/// </remarks>
[Collection(IntegrationCollection.Name)]
public sealed class SalonWorkingHoursApiTests
{
    private static readonly TimeZoneInfo SalonTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static readonly DateOnly Today = DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTime(Now, SalonTimeZone).DateTime);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresFixture _database;

    public SalonWorkingHoursApiTests(PostgresFixture database)
    {
        _database = database;
    }

    /// <summary>
    /// <c>PUT</c> семи дней возвращает <c>200</c> и список мастеров вне рамки; <c>GET</c>
    /// того же маршрута отдаёт семь дней, а у салона без часов — пустой массив.
    /// </summary>
    [Fact(Timeout = 180_000)]
    public async Task Replacing_hours_lists_barbers_outside_and_read_returns_the_week()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Salon Hours Barber");

        // Ноль строк — «не задано»: пустой массив, а не «салон всегда закрыт».
        using (var beforeHours = await app.Client.GetAsync(SalonHoursUrl(barber.Salon.Id)))
        {
            Assert.Equal(HttpStatusCode.OK, beforeHours.StatusCode);

            var empty = await beforeHours.Content.ReadFromJsonAsync<SalonWorkingHoursResponse>(JsonOptions);
            Assert.NotNull(empty);
            Assert.Empty(empty.WorkingHours);
        }

        var admin = await CreateAdminAsync(app);
        await app.AuthenticateAsync(admin.Email.Value);

        var week = SalonWeek(new TimeOnly(10, 0), new TimeOnly(20, 0), DayOfWeek.Sunday);

        // Мастер работает 00:00–23:59: новая рамка 10:00–20:00 с воскресным выходным
        // оставляет его снаружи всех семи дней.
        var outside = await ReplaceSalonHoursAsync(app, barber.Salon.Id, week);
        var violation = Assert.Single(outside.Affected);
        Assert.Equal(barber.Profile.Id, violation.BarberProfileId);
        Assert.Equal("Salon Hours Barber", violation.DisplayName);
        Assert.Equal(WeekOrder(), violation.Days);

        // GET открыт анонимно, как каталог.
        app.Client.DefaultRequestHeaders.Authorization = null;

        using (var read = await app.Client.GetAsync(SalonHoursUrl(barber.Salon.Id)))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);

            var body = await read.Content.ReadFromJsonAsync<SalonWorkingHoursResponse>(JsonOptions);
            Assert.NotNull(body);
            Assert.Equal(7, body.WorkingHours.Count);

            var monday = Assert.Single(body.WorkingHours, day => day.DayOfWeek == DayOfWeek.Monday);
            Assert.False(monday.IsDayOff);
            Assert.Equal(new TimeOnly(10, 0), monday.StartTime);
            Assert.Equal(new TimeOnly(20, 0), monday.EndTime);

            var sunday = Assert.Single(body.WorkingHours, day => day.DayOfWeek == DayOfWeek.Sunday);
            Assert.True(sunday.IsDayOff);
            Assert.Equal(TimeOnly.MinValue, sunday.StartTime);
        }

        // Приводим график мастера внутрь рамки: повторная запись часов больше никого не задевает.
        await app.AuthenticateAsync(barber.User.Email.Value);
        await ReplaceBarberWeekAsync(
            app,
            barber,
            new TimeOnly(10, 0),
            new TimeOnly(20, 0),
            DayOfWeek.Sunday);

        await app.AuthenticateAsync(admin.Email.Value);
        var inside = await ReplaceSalonHoursAsync(app, barber.Salon.Id, week);
        Assert.Empty(inside.Affected);
    }

    /// <summary>
    /// <c>GET api/barber-profiles/{id}/schedule</c>: у салона есть <c>kind</c> и <c>workingHours</c>
    /// (семь дней), а без часов <c>workingHours</c> — <c>null</c>/отсутствует. Тот же контракт
    /// проверяется у <c>GET api/barber-profiles/{id}/salons</c>.
    /// </summary>
    [Fact(Timeout = 180_000)]
    public async Task Schedule_read_carries_salon_kind_and_working_hours()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Schedule Frame Barber");

        await app.AuthenticateAsync(barber.User.Email.Value);

        var before = await GetScheduleAsync(app, barber.Profile.Id);
        var salonBefore = Assert.Single(before.Salons);
        Assert.Equal(PlaceKind.Salon, salonBefore.Kind);
        Assert.Null(salonBefore.WorkingHours);

        await AssertWorkingHoursNotSetInScheduleAsync(app, barber.Profile.Id);

        var admin = await CreateAdminAsync(app);
        await app.AuthenticateAsync(admin.Email.Value);
        await ReplaceSalonHoursAsync(
            app,
            barber.Salon.Id,
            SalonWeek(new TimeOnly(10, 0), new TimeOnly(20, 0), DayOfWeek.Sunday));

        await app.AuthenticateAsync(barber.User.Email.Value);

        var after = await GetScheduleAsync(app, barber.Profile.Id);
        var salon = Assert.Single(after.Salons);
        Assert.Equal(PlaceKind.Salon, salon.Kind);

        var hours = salon.WorkingHours;
        Assert.NotNull(hours);
        Assert.Equal(7, hours.Count);
        Assert.Equal(DayOfWeek.Monday, hours[0].DayOfWeek);
        Assert.Equal(new TimeOnly(10, 0), hours[0].StartTime);
        Assert.Equal(new TimeOnly(20, 0), hours[0].EndTime);
        Assert.Equal(DayOfWeek.Sunday, hours[6].DayOfWeek);
        Assert.True(hours[6].IsDayOff);

        await AssertWorkingHoursArrayInScheduleAsync(app, barber.Profile.Id, expectedDays: 7);

        using (var summaryResponse = await app.Client.GetAsync(
                   $"api/barber-profiles/{barber.Profile.Id}/salons"))
        {
            Assert.Equal(HttpStatusCode.OK, summaryResponse.StatusCode);

            var summaries = await summaryResponse.Content
                .ReadFromJsonAsync<BarberSalonSummaryResponse[]>(JsonOptions);
            Assert.NotNull(summaries);

            var summary = Assert.Single(summaries);
            Assert.Equal(PlaceKind.Salon, summary.Kind);

            var summaryHours = summary.WorkingHours;
            Assert.NotNull(summaryHours);
            Assert.Equal(7, summaryHours.Count);
        }
    }

    /// <summary>
    /// Запись графика за рамкой отклоняется <c>409 barberSchedule.outsideSalonHours</c> и ничего
    /// не сохраняет; график внутри рамки (касание границ — норма) сохраняется.
    /// </summary>
    [Fact(Timeout = 180_000)]
    public async Task Barber_schedule_outside_salon_hours_is_rejected_and_inside_is_saved()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Outside Frame Barber");

        var admin = await CreateAdminAsync(app);
        await app.AuthenticateAsync(admin.Email.Value);
        await ReplaceSalonHoursAsync(
            app,
            barber.Salon.Id,
            SalonWeek(new TimeOnly(10, 0), new TimeOnly(20, 0), DayOfWeek.Sunday));

        await app.AuthenticateAsync(barber.User.Email.Value);

        using (var outside = await app.Client.PutAsJsonAsync(
                   BarberWeekUrl(barber),
                   new ReplaceWorkingSchedulesRequest(
                       BarberWeek(new TimeOnly(10, 0), new TimeOnly(21, 0), DayOfWeek.Sunday)),
                   JsonOptions))
        {
            Assert.Equal(HttpStatusCode.Conflict, outside.StatusCode);

            var body = await outside.Content.ReadAsStringAsync();
            Assert.Contains(
                "\"errorCodes\":[\"barberSchedule.outsideSalonHours\"]",
                body,
                StringComparison.Ordinal);
            Assert.Contains("is outside the salon hours", body, StringComparison.Ordinal);
        }

        // Отказ ничего не сохранил: неделя мастера осталась прежней (00:00–23:59).
        var unchanged = await GetScheduleAsync(app, barber.Profile.Id);
        var unchangedMonday = Assert.Single(
            unchanged.Salons.Single().Weekly,
            day => day.DayOfWeek == DayOfWeek.Monday);
        Assert.Equal(TimeOnly.MinValue, unchangedMonday.StartTime);
        Assert.Equal(new TimeOnly(23, 59), unchangedMonday.EndTime);

        await ReplaceBarberWeekAsync(
            app,
            barber,
            new TimeOnly(10, 0),
            new TimeOnly(19, 0),
            DayOfWeek.Sunday);

        var saved = await GetScheduleAsync(app, barber.Profile.Id);
        var monday = Assert.Single(
            saved.Salons.Single().Weekly,
            day => day.DayOfWeek == DayOfWeek.Monday);
        Assert.False(monday.IsDayOff);
        Assert.Equal(new TimeOnly(10, 0), monday.StartTime);
        Assert.Equal(new TimeOnly(19, 0), monday.EndTime);

        var sunday = Assert.Single(
            saved.Salons.Single().Weekly,
            day => day.DayOfWeek == DayOfWeek.Sunday);
        Assert.True(sunday.IsDayOff);
    }

    /// <summary>
    /// Слоты подрезаются закрытием салона: мастер до 21:00 при салоне до 20:00 не продаёт
    /// ничего после 20:00, а выходной салона закрывает день целиком.
    /// </summary>
    [Fact(Timeout = 180_000)]
    public async Task Slots_stop_at_salon_close_and_salon_day_off_closes_the_day()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Clipped Slots Barber");

        // Часов салона ещё нет — мастер сохраняет свой график до 21:00.
        await app.AuthenticateAsync(barber.User.Email.Value);
        await ReplaceBarberWeekAsync(
            app,
            barber,
            new TimeOnly(10, 0),
            new TimeOnly(21, 0),
            dayOff: null);

        var admin = await CreateAdminAsync(app);
        await app.AuthenticateAsync(admin.Email.Value);
        var update = await ReplaceSalonHoursAsync(
            app,
            barber.Salon.Id,
            SalonWeek(new TimeOnly(10, 0), new TimeOnly(20, 0), DayOfWeek.Sunday));

        // Уже сохранённый график не отменяется, но попадает в список вылезших.
        Assert.Single(update.Affected);

        var openDate = NextOpenDate();
        var slots = await GetSlotsAsync(app, barber.Profile.Id, barber.Salon.Id, openDate);

        Assert.True(slots.IsWorkingDay);
        Assert.NotEmpty(slots.Slots);

        // Ни один слот не заканчивается позже 20:00 локального времени салона.
        Assert.All(
            slots.Slots,
            slot =>
            {
                Assert.InRange(LocalTime(slot.StartAt), new TimeOnly(10, 0), new TimeOnly(20, 0));
                Assert.InRange(LocalTime(slot.EndAt), new TimeOnly(10, 0), new TimeOnly(20, 0));
            });

        Assert.Equal(Local(openDate, 20, 0), slots.Slots[^1].EndAt);

        var dayOffDate = NextDayOfWeek(DayOfWeek.Sunday);
        var dayOffSlots = await GetSlotsAsync(app, barber.Profile.Id, barber.Salon.Id, dayOffDate);

        Assert.False(dayOffSlots.IsWorkingDay);
        Assert.Empty(dayOffSlots.Slots);
    }

    /// <summary>
    /// Бронь на 20:30 при закрытии салона в 20:00 падает существующим
    /// <c>409 booking.create.startAt.outsideSchedule</c>, а слот внутри часов продаётся.
    /// </summary>
    [Fact(Timeout = 180_000)]
    public async Task Booking_starting_after_salon_close_is_rejected_as_outside_schedule()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("Closed Booking Barber");

        var admin = await CreateAdminAsync(app);
        await app.AuthenticateAsync(admin.Email.Value);
        await ReplaceSalonHoursAsync(
            app,
            barber.Salon.Id,
            SalonWeek(new TimeOnly(10, 0), new TimeOnly(20, 0), DayOfWeek.Sunday));

        var customer = await app.CreateUserAsync(CustomerEmail());
        await app.AuthenticateAsync(customer.Email.Value);

        var date = NextOpenDate(daysAhead: 30);

        using (var closed = await CreateBookingAsync(app.Client, barber, Local(date, 20, 30)))
        {
            Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
            Assert.Contains(
                "\"errorCodes\":[\"booking.create.startAt.outsideSchedule\"]",
                await closed.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        // Контроль: слот внутри часов салона в тот же день по-прежнему продаётся.
        using (var inside = await CreateBookingAsync(app.Client, barber, Local(date, 19, 30)))
        {
            Assert.Equal(HttpStatusCode.Created, inside.StatusCode);
        }
    }

    /// <summary>
    /// Чтение часов открыто анонимно, запись и снятие — только владельцу или администратору:
    /// аноним получает <c>401</c>, чужой барбер — <c>403</c>, администратор правит и снимает.
    /// </summary>
    [Fact(Timeout = 180_000)]
    public async Task Reading_hours_is_anonymous_but_writes_require_owner_or_admin()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var salon = await data.CreateSalonAsync("Working Hours Authorization Salon");
        var week = SalonWeek(new TimeOnly(10, 0), new TimeOnly(20, 0), DayOfWeek.Sunday);

        using (var anonymousRead = await app.Client.GetAsync(SalonHoursUrl(salon.Id)))
        {
            Assert.Equal(HttpStatusCode.OK, anonymousRead.StatusCode);
        }

        using (var anonymousPut = await app.Client.PutAsJsonAsync(
                   SalonHoursUrl(salon.Id),
                   new UpdateSalonWorkingHoursRequest(week),
                   JsonOptions))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousPut.StatusCode);
        }

        using (var anonymousDelete = await app.Client.DeleteAsync(SalonHoursUrl(salon.Id)))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousDelete.StatusCode);
        }

        // Чужой барбер не владеет салоном (у админского салона owner_user_id = null).
        var otherEmail = $"hours-other-barber-{Guid.NewGuid():N}@barbersearch.test";
        await data.CreateBarberProfileAsync("Other Hours Barber", otherEmail);
        await app.AuthenticateAsync(otherEmail);

        using (var forbidden = await app.Client.PutAsJsonAsync(
                   SalonHoursUrl(salon.Id),
                   new UpdateSalonWorkingHoursRequest(week),
                   JsonOptions))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            Assert.Contains(
                "auth.forbidden",
                await forbidden.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        // Владелец своего салона часы меняет: создаём салон путём барбера.
        var ownerEmail = $"hours-owner-barber-{Guid.NewGuid():N}@barbersearch.test";
        var ownerProfile = await data.CreateBarberProfileAsync("Hours Owner Barber", ownerEmail);
        await LinkBarberProfileAsync(app, ownerProfile.UserId, ownerProfile.Id);
        await app.AuthenticateAsync(ownerEmail);

        using (var ownSalon = await TestApp.PostJsonAsync(
                         app.Client,
                         "api/salons/own",
                         NewSalonRequest("Owner Working Hours Salon")))
        {
            Assert.Equal(HttpStatusCode.Created, ownSalon.StatusCode);

            var created = await ownSalon.Content.ReadFromJsonAsync<CreatedResourceResponse>();
            Assert.NotNull(created);

            await ReplaceSalonHoursAsync(app, created.Id, week);
        }

        var admin = await CreateAdminAsync(app);
        await app.AuthenticateAsync(admin.Email.Value);

        await ReplaceSalonHoursAsync(app, salon.Id, week);

        using (var cleared = await app.Client.DeleteAsync(SalonHoursUrl(salon.Id)))
        {
            Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
        }

        using (var afterClear = await app.Client.GetAsync(SalonHoursUrl(salon.Id)))
        {
            Assert.Equal(HttpStatusCode.OK, afterClear.StatusCode);

            var body = await afterClear.Content.ReadFromJsonAsync<SalonWorkingHoursResponse>(JsonOptions);
            Assert.NotNull(body);
            Assert.Empty(body.WorkingHours);
        }
    }

    /// <summary>
    /// Регрессия обратной совместимости: салон без часов ничего не ограничивает — график
    /// мастера до 21:00 сохраняется, последний слот заканчивается в 21:00, запись на 20:30
    /// проходит.
    /// </summary>
    [Fact(Timeout = 180_000)]
    public async Task Salon_without_working_hours_keeps_the_previous_behaviour()
    {
        await using var app = await TestApp.StartAsync(_database);
        var data = new TestData(app);
        var barber = await data.CreateBookableBarberAsync("No Frame Barber");

        await app.AuthenticateAsync(barber.User.Email.Value);

        using (var hours = await app.Client.GetAsync(SalonHoursUrl(barber.Salon.Id)))
        {
            Assert.Equal(HttpStatusCode.OK, hours.StatusCode);

            var body = await hours.Content.ReadFromJsonAsync<SalonWorkingHoursResponse>(JsonOptions);
            Assert.NotNull(body);
            Assert.Empty(body.WorkingHours);
        }

        // Старый график мастера принимается как раньше: рамки нет.
        await ReplaceBarberWeekAsync(
            app,
            barber,
            new TimeOnly(10, 0),
            new TimeOnly(21, 0),
            dayOff: null);

        var date = NextOpenDate();
        var slots = await GetSlotsAsync(app, barber.Profile.Id, barber.Salon.Id, date);

        Assert.True(slots.IsWorkingDay);
        Assert.NotEmpty(slots.Slots);
        Assert.Equal(Local(date, 21, 0), slots.Slots[^1].EndAt);

        // Слот 20:30–21:00 по-прежнему продаётся: салон часов не задавал.
        var customer = await app.CreateUserAsync(CustomerEmail());
        await app.AuthenticateAsync(customer.Email.Value);

        using (var late = await CreateBookingAsync(app.Client, barber, Local(date, 20, 30)))
        {
            Assert.Equal(HttpStatusCode.Created, late.StatusCode);
        }
    }

    private static DayOfWeek[] WeekOrder() =>
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday
    ];

    private static IReadOnlyList<SalonWorkingHoursDayRequest> SalonWeek(
        TimeOnly start,
        TimeOnly end,
        DayOfWeek dayOff) =>
    [
        SalonDay(DayOfWeek.Monday, start, end, dayOff),
        SalonDay(DayOfWeek.Tuesday, start, end, dayOff),
        SalonDay(DayOfWeek.Wednesday, start, end, dayOff),
        SalonDay(DayOfWeek.Thursday, start, end, dayOff),
        SalonDay(DayOfWeek.Friday, start, end, dayOff),
        SalonDay(DayOfWeek.Saturday, start, end, dayOff),
        SalonDay(DayOfWeek.Sunday, start, end, dayOff)
    ];

    private static SalonWorkingHoursDayRequest SalonDay(
        DayOfWeek day,
        TimeOnly start,
        TimeOnly end,
        DayOfWeek dayOff)
        => day == dayOff
            ? new SalonWorkingHoursDayRequest(day, true, TimeOnly.MinValue, TimeOnly.MinValue)
            : new SalonWorkingHoursDayRequest(day, false, start, end);

    private static IReadOnlyList<ReplaceWorkingScheduleDayRequest> BarberWeek(
        TimeOnly start,
        TimeOnly end,
        DayOfWeek? dayOff = null) =>
    [
        BarberDay(DayOfWeek.Monday, start, end, dayOff),
        BarberDay(DayOfWeek.Tuesday, start, end, dayOff),
        BarberDay(DayOfWeek.Wednesday, start, end, dayOff),
        BarberDay(DayOfWeek.Thursday, start, end, dayOff),
        BarberDay(DayOfWeek.Friday, start, end, dayOff),
        BarberDay(DayOfWeek.Saturday, start, end, dayOff),
        BarberDay(DayOfWeek.Sunday, start, end, dayOff)
    ];

    private static ReplaceWorkingScheduleDayRequest BarberDay(
        DayOfWeek day,
        TimeOnly start,
        TimeOnly end,
        DayOfWeek? dayOff)
        => day == dayOff
            ? new ReplaceWorkingScheduleDayRequest(day, true, TimeOnly.MinValue, TimeOnly.MinValue)
            : new ReplaceWorkingScheduleDayRequest(day, false, start, end);

    /// <summary>
    /// Первая дата не раньше <c>today + daysAhead</c>, когда салон открыт (воскресенье — выходной).
    /// </summary>
    private static DateOnly NextOpenDate(int daysAhead = 28)
    {
        var date = Today.AddDays(daysAhead);

        while (date.DayOfWeek == DayOfWeek.Sunday)
        {
            date = date.AddDays(1);
        }

        return date;
    }

    /// <summary>
    /// Первая дата нужного дня недели не раньше <c>today + daysAhead</c>.
    /// </summary>
    private static DateOnly NextDayOfWeek(DayOfWeek dayOfWeek, int daysAhead = 28)
    {
        var date = Today.AddDays(daysAhead);

        while (date.DayOfWeek != dayOfWeek)
        {
            date = date.AddDays(1);
        }

        return date;
    }

    /// <summary>
    /// Местное время салона (Europe/Berlin) как момент UTC.
    /// </summary>
    private static DateTimeOffset Local(DateOnly date, int hour, int minute = 0)
    {
        var local = date.ToDateTime(new TimeOnly(hour, minute));

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, SalonTimeZone));
    }

    /// <summary>
    /// Локальное время салона для UTC-инстанта из ответа слотов.
    /// </summary>
    private static TimeOnly LocalTime(DateTimeOffset instant)
        => TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, SalonTimeZone).DateTime);

    private static string SalonHoursUrl(Guid salonId)
        => $"api/salons/{salonId}/working-hours";

    private static string BarberWeekUrl(SeededBarber barber)
        => $"api/barber-profiles/{barber.Profile.Id}/salons/{barber.Salon.Id}/working-schedules";

    private static string CustomerEmail()
        => $"working-hours-customer-{Guid.NewGuid():N}@barbersearch.test";

    private static async Task<User> CreateAdminAsync(TestApp app)
        => await app.CreateUserAsync(
            $"working-hours-admin-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Admin);

    /// <summary>
    /// Связывает пользователя с профилем барбера: без claim'а <c>barber_profile_id</c>
    /// политика <c>BarberOnly</c> не пустит в <c>POST api/salons/own</c>.
    /// </summary>
    private static async Task LinkBarberProfileAsync(
        TestApp app,
        Guid userId,
        Guid barberProfileId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var user = await db.Users.SingleAsync(candidate => candidate.Id == userId);
        var linked = user.LinkBarberProfile(barberProfileId);

        Assert.True(linked.IsSuccess, "The test user must be linked to its barber profile.");

        await db.SaveChangesAsync();
    }

    private static CreateSalonRequest NewSalonRequest(string name)
        => new(
            name,
            "Teststrasse 1",
            "Berlin",
            "Germany",
            "Europe/Berlin",
            52.5200,
            13.4050,
            null,
            null,
            null);

    private static async Task<SalonWorkingHoursUpdateResponse> ReplaceSalonHoursAsync(
        TestApp app,
        Guid salonId,
        IReadOnlyList<SalonWorkingHoursDayRequest> days)
    {
        using var response = await app.Client.PutAsJsonAsync(
            SalonHoursUrl(salonId),
            new UpdateSalonWorkingHoursRequest(days),
            JsonOptions);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content
            .ReadFromJsonAsync<SalonWorkingHoursUpdateResponse>(JsonOptions);
        Assert.NotNull(body);

        return body;
    }

    private static async Task ReplaceBarberWeekAsync(
        TestApp app,
        SeededBarber barber,
        TimeOnly start,
        TimeOnly end,
        DayOfWeek? dayOff)
    {
        using var response = await app.Client.PutAsJsonAsync(
            BarberWeekUrl(barber),
            new ReplaceWorkingSchedulesRequest(BarberWeek(start, end, dayOff)),
            JsonOptions);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<BarberScheduleResponse> GetScheduleAsync(
        TestApp app,
        Guid barberProfileId)
    {
        using var response = await app.Client.GetAsync(
            $"api/barber-profiles/{barberProfileId}/schedule");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<BarberScheduleResponse>(JsonOptions);
        Assert.NotNull(body);

        return body;
    }

    private static async Task<BarberSlotsResponse> GetSlotsAsync(
        TestApp app,
        Guid barberProfileId,
        Guid salonId,
        DateOnly date)
    {
        using var response = await app.Client.GetAsync(
            $"api/barbers/{barberProfileId}/slots?date={date:yyyy-MM-dd}&salonId={salonId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<BarberSlotsResponse>(JsonOptions);
        Assert.NotNull(body);

        return body;
    }

    private static Task<HttpResponseMessage> CreateBookingAsync(
        HttpClient client,
        SeededBarber barber,
        DateTimeOffset start)
        => client.PostAsJsonAsync(
            "api/bookings",
            new CreateBookingRequest(
                barber.Profile.Id,
                barber.Service.Id,
                barber.Salon.Id,
                start,
                $"working-hours-{Guid.NewGuid():N}",
                "working hours integration test"));

    /// <summary>
    /// В расписании у салона без часов <c>workingHours</c> — <c>null</c> или отсутствует;
    /// <c>kind</c> обязателен всегда.
    /// </summary>
    private static async Task AssertWorkingHoursNotSetInScheduleAsync(
        TestApp app,
        Guid barberProfileId)
    {
        using var response = await app.Client.GetAsync(
            $"api/barber-profiles/{barberProfileId}/schedule");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var salon = document.RootElement.GetProperty("salons")[0];

        Assert.Equal("Salon", salon.GetProperty("kind").GetString());
        Assert.True(
            !salon.TryGetProperty("workingHours", out var hours)
            || hours.ValueKind == JsonValueKind.Null,
            "A salon without working hours must expose workingHours as null or omit the property.");
    }

    /// <summary>
    /// В расписании у салона с часами <c>workingHours</c> — массив семи дней Monday..Sunday.
    /// </summary>
    private static async Task AssertWorkingHoursArrayInScheduleAsync(
        TestApp app,
        Guid barberProfileId,
        int expectedDays)
    {
        using var response = await app.Client.GetAsync(
            $"api/barber-profiles/{barberProfileId}/schedule");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var salon = document.RootElement.GetProperty("salons")[0];
        var hours = salon.GetProperty("workingHours");

        Assert.Equal(JsonValueKind.Array, hours.ValueKind);
        Assert.Equal(expectedDays, hours.GetArrayLength());
        Assert.Equal("Monday", hours[0].GetProperty("dayOfWeek").GetString());
        Assert.Equal("Sunday", hours[expectedDays - 1].GetProperty("dayOfWeek").GetString());
    }
}
