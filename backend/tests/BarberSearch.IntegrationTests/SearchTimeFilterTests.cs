using System.Net;
using System.Text.Json;
using BarberSearch.Application.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.HairServices;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Фильтр поиска по времени: клиент находит мастеров, у которых визит целиком помещается
/// в свободное окно хотя бы одного публичного салона.
/// </summary>
/// <remarks>
/// Часы теста фиксированы (<see cref="MutableTimeProvider"/>), поэтому «сегодня», «в будущем»
/// и локальное время салона не зависят от дня прогона. Салон — Europe/Berlin: в декабре
/// это UTC+1, и все окна считаются в его стенных часах. Каждый сценарий поднимает свой хост
/// и чистую базу, поэтому наборы барберов не пересекаются.
/// </remarks>
[Collection(IntegrationCollection.Name)]
public sealed class SearchTimeFilterTests
{
    /// <summary>Момент «сейчас»: 15.12.2026 08:00 UTC.</summary>
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);

    /// <summary>Локальная дата салона, на которую ищутся свободные мастера.</summary>
    private static readonly DateOnly Date = new(2026, 12, 16);

    private const string SalonTimeZoneId = "Europe/Berlin";

    private readonly PostgresFixture _database;

    public SearchTimeFilterTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task Time_filter_returns_only_barbers_free_for_the_whole_visit()
    {
        await using var app = await StartAsync();
        var data = new TestData(app);
        var customer = await app.CreateUserAsync(
            $"search-time-{Guid.NewGuid():N}@barbersearch.test");

        var free = await data.CreateBookableBarberAsync("Free Barber");
        var booked = await data.CreateBookableBarberAsync("Booked Barber");
        var buffered = await data.CreateBookableBarberAsync(
            "Buffered Barber",
            bufferMinutes: 15);

        await data.CreateBookingAsync(
            booked,
            customer.Id,
            Local(10, 0),
            BookingStatus.Confirmed);
        await data.CreateBookingAsync(
            buffered,
            customer.Id,
            Local(11, 0),
            BookingStatus.Confirmed);

        // 10:00–10:30 занято у booked: визит в 10:00 и в 10:15 пересекается с бронью.
        var atTen = await ReadIdsAsync(app.Client, TimeUrl(new TimeOnly(10, 0)));
        Assert.Equal(2, atTen.Count);
        Assert.Contains(free.Profile.Id, atTen);
        Assert.Contains(buffered.Profile.Id, atTen);
        Assert.DoesNotContain(booked.Profile.Id, atTen);

        var atTenFifteen = await ReadIdsAsync(app.Client, TimeUrl(new TimeOnly(10, 15)));
        Assert.Equal(2, atTenFifteen.Count);
        Assert.Contains(free.Profile.Id, atTenFifteen);
        Assert.Contains(buffered.Profile.Id, atTenFifteen);
        Assert.DoesNotContain(booked.Profile.Id, atTenFifteen);

        // 10:45: визит 10:45–11:15 вместе с буфером 15 минут (до 11:30) задевает
        // бронь buffered 11:00–11:30; у booked бронза уже закончилась.
        var atTenFortyFive = await ReadIdsAsync(app.Client, TimeUrl(new TimeOnly(10, 45)));
        Assert.Equal(2, atTenFortyFive.Count);
        Assert.Contains(free.Profile.Id, atTenFortyFive);
        Assert.Contains(booked.Profile.Id, atTenFortyFive);
        Assert.DoesNotContain(buffered.Profile.Id, atTenFortyFive);
    }

    [Fact(Timeout = 180_000)]
    public async Task Time_filter_respects_time_off_day_off_and_salon_hours()
    {
        await using var app = await StartAsync();
        var data = new TestData(app);

        var free = await data.CreateBookableBarberAsync("Free Barber");
        var away = await data.CreateBookableBarberAsync("Away Barber");
        var dayOff = await data.CreateBookableBarberAsync("Day Off Barber");
        var narrow = await data.CreateBookableBarberAsync("Narrow Barber");

        await data.AddTimeOffAsync(away.Profile.Id, Local(10, 0), Local(12, 0));
        await data.SetScheduleExceptionAsync(
            dayOff.Profile.Id,
            dayOff.Salon.Id,
            Date,
            isDayOff: true);
        await data.SetScheduleExceptionAsync(
            narrow.Profile.Id,
            narrow.Salon.Id,
            Date,
            isDayOff: false,
            new TimeOnly(12, 0),
            new TimeOnly(18, 0));

        // 11:00: free свободен; away в отпуске; dayOff закрыт исключением;
        // narrow ещё не открылся (12:00).
        var atEleven = await ReadIdsAsync(app.Client, TimeUrl(new TimeOnly(11, 0)));
        Assert.Equal(new[] { free.Profile.Id }, atEleven);

        // 13:00: free и away (отпуск закончился в 12:00) и narrow (окно 12:00–18:00).
        var atThirteen = await ReadIdsAsync(app.Client, TimeUrl(new TimeOnly(13, 0)));
        Assert.Equal(3, atThirteen.Count);
        Assert.Contains(free.Profile.Id, atThirteen);
        Assert.Contains(away.Profile.Id, atThirteen);
        Assert.Contains(narrow.Profile.Id, atThirteen);
        Assert.DoesNotContain(dayOff.Profile.Id, atThirteen);
    }

    [Fact(Timeout = 180_000)]
    public async Task Time_filter_accepts_a_non_primary_public_salon()
    {
        await using var app = await StartAsync();
        var data = new TestData(app);

        var barber = await data.CreateBookableBarberAsync("Two Salon Barber");

        // Основной салон закрыт на дату, а неосновной публичный работает 10:00–18:00:
        // профиль обязан найтись именно по неосновному салону.
        await data.SetScheduleExceptionAsync(
            barber.Profile.Id,
            barber.Salon.Id,
            Date,
            isDayOff: true);

        var secondary = await data.CreateSalonAsync(
            "Secondary Salon",
            timeZoneId: SalonTimeZoneId);
        await data.AttachSalonAsync(barber.Profile.Id, secondary.Id);
        await data.AddWorkingScheduleAsync(
            barber.Profile.Id,
            secondary.Id,
            Date.DayOfWeek,
            new TimeOnly(10, 0),
            new TimeOnly(18, 0));

        Assert.Equal(
            [barber.Profile.Id],
            await ReadIdsAsync(app.Client, TimeUrl(new TimeOnly(11, 0))));

        // До открытия неосновного салона визита нет.
        Assert.Empty(await ReadIdsAsync(app.Client, TimeUrl(new TimeOnly(9, 0))));
    }

    [Fact(Timeout = 180_000)]
    public async Task Time_filter_uses_the_selected_hair_service_duration()
    {
        await using var app = await StartAsync();
        var data = new TestData(app);

        var barber = await data.CreateBookableBarberAsync("Duration Barber");

        // Окно дня сужено до 10:00–11:00: 30-минутный визит в 10:00 успевает,
        // 90-минутный — нет.
        await data.SetScheduleExceptionAsync(
            barber.Profile.Id,
            barber.Salon.Id,
            Date,
            isDayOff: false,
            new TimeOnly(10, 0),
            new TimeOnly(11, 0));

        var longService = await data.CreateHairServiceAsync(
            "Long Service",
            ServiceCategory.Haircut,
            defaultDurationMinutes: 90);
        await data.AttachHairServiceAsync(
            barber.Profile.Id,
            longService.Id,
            durationMinutes: 90);

        Assert.Equal(
            [barber.Profile.Id],
            await ReadIdsAsync(app.Client, TimeUrl(new TimeOnly(10, 0))));
        Assert.Equal(
            [barber.Profile.Id],
            await ReadIdsAsync(
                app.Client,
                TimeUrl(new TimeOnly(10, 0), hairServiceId: barber.HairService.Id)));
        Assert.Empty(
            await ReadIdsAsync(
                app.Client,
                TimeUrl(new TimeOnly(10, 0), hairServiceId: longService.Id)));
    }

    [Fact(Timeout = 180_000)]
    public async Task Time_filter_parses_formats_defaults_the_date_and_rejects_garbage()
    {
        await using var app = await StartAsync();
        var data = new TestData(app);

        var barber = await data.CreateBookableBarberAsync("Clock Barber");

        // HH:mm:ss принимается наравне с HH:mm.
        Assert.Equal(
            [barber.Profile.Id],
            await ReadIdsAsync(app.Client, $"api/barbers?date={Date:yyyy-MM-dd}&time=10:00:00"));

        // Без даты — «сегодня» по часам сервера: 15.12.2026, 10:00 в Берлине уже в будущем.
        Assert.Contains(
            barber.Profile.Id,
            await ReadIdsAsync(app.Client, "api/barbers?time=10:00"));

        // Пустое значение — отсутствие фильтра, а не 00:00.
        Assert.Contains(
            barber.Profile.Id,
            await ReadIdsAsync(app.Client, $"api/barbers?date={Date:yyyy-MM-dd}&time="));

        // Прошедшее время сегодня: 05:00 в Берлине — это 04:00 UTC, раньше «сейчас».
        Assert.Empty(
            await ReadIdsAsync(
                app.Client,
                "api/barbers?date=2026-12-15&time=05:00"));

        foreach (var invalid in new[] { "xx", "1", "1030", "9:05", "25:00", "10:60", "24:00" })
        {
            await AssertInvalidTimeAsync(
                app.Client,
                $"api/barbers?date={Date:yyyy-MM-dd}&time={Uri.EscapeDataString(invalid)}");
        }
    }

    /// <summary>
    /// Поднимает хост с зафиксированными часами: «сегодня» и «в будущем» не зависят
    /// от дня прогона.
    /// </summary>
    private async Task<TestApp> StartAsync()
    {
        var clock = new MutableTimeProvider();
        clock.SetUtcNow(FixedNow);

        return await TestApp.StartAsync(_database, timeProvider: clock);
    }

    private static string TimeUrl(TimeOnly time, Guid? hairServiceId = null)
    {
        var url = $"api/barbers?date={Date:yyyy-MM-dd}&time={time.Hour:D2}:{time.Minute:D2}";

        return hairServiceId is { } serviceId
            ? $"{url}&hairServiceId={serviceId}"
            : url;
    }

    /// <summary>
    /// Локальное время даты поиска в UTC: салон — Europe/Berlin (в декабре UTC+1).
    /// </summary>
    private static DateTimeOffset Local(int hour, int minute)
    {
        Assert.True(
            SalonTimeZone.TryResolve(SalonTimeZoneId, out var timeZone),
            $"The '{SalonTimeZoneId}' time zone must be resolvable on the test host.");

        return SalonTimeZone.ToUtc(Date.ToDateTime(new TimeOnly(hour, minute)), timeZone)
            ?? throw new InvalidOperationException(
                $"The local time {hour:D2}:{minute:D2} does not exist on {Date}.");
    }

    private static async Task<List<Guid>> ReadIdsAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);

        return document.RootElement
            .GetProperty("items")
            .EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid())
            .ToList();
    }

    private static async Task AssertInvalidTimeAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("barberSearch.time.invalid", body, StringComparison.Ordinal);
    }
}
