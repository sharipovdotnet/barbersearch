using BarberSearch.Application.BarberProfiles.GetBarberSlots;
using BarberSearch.Application.Common;
using BarberSearch.Infrastructure.Postgresql.Repositories;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Чистая проверка доступности визита: окно дня, отпуск, бронь, буфер, «в будущем»
/// и дыра перехода на летнее время.
/// </summary>
/// <remarks>
/// <see cref="BarberSearchAvailability"/> — та же пара <c>SalonHoursFrame.Apply</c> +
/// <c>SlotGrid.Fit</c>, что у сетки слотов, но без базы: тест фиксирует семантику
/// «свободен в произвольное HH:mm», не поднимая PostgreSQL. Сквозной пакетный расчёт
/// по нескольким салонам проверяет интеграционный тест поиска.
/// </remarks>
public class BarberSearchAvailabilityTests
{
    /// <summary>Понедельник, обычный рабочий день салона.</summary>
    private static readonly DateOnly Monday = new(2026, 12, 14);

    private static readonly TimeOnly Open = new(10, 0);
    private static readonly TimeOnly Close = new(20, 0);

    /// <summary>Момент «сейчас» до даты визита: проверка «в будущем» не мешает сценарию.</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly TimeZoneInfo Berlin = ResolveBerlin();

    [Fact]
    public void Visit_WithArbitraryStartInsideFreeWindow_Fits()
    {
        // Клиент вправе запросить 10:07: выравнивание на шаг сетки не требуется,
        // проверяется фактическое свободное окно.
        Assert.True(IsAvailable(new TimeOnly(10, 7)));
    }

    [Theory]
    [InlineData(9, 59)]
    [InlineData(19, 45)]
    [InlineData(20, 0)]
    public void Visit_OutsideWorkingHours_DoesNotFit(int hour, int minute)
        => Assert.False(IsAvailable(new TimeOnly(hour, minute)));

    [Fact]
    public void Visit_ExactlyAtTheEndOfTheWindow_Fits()
    {
        // Визит 30 минут в 19:30 заканчивается ровно в закрытие — это норма.
        Assert.True(IsAvailable(new TimeOnly(19, 30)));
    }

    [Fact]
    public void Visit_OnNonWorkingDay_DoesNotFit()
    {
        Assert.False(IsAvailable(new TimeOnly(12, 0), isWorkingDay: false));
    }

    [Fact]
    public void Visit_OnSalonDayOff_DoesNotFit()
    {
        var salonHours = Week();
        salonHours[Array.IndexOf(Enum.GetValues<DayOfWeek>(), Monday.DayOfWeek)] =
            new SalonHoursRow(Monday.DayOfWeek, IsDayOff: true, Open, Close);

        Assert.False(IsAvailable(new TimeOnly(12, 0), salonHours: salonHours));
    }

    [Fact]
    public void Visit_OutsideNarrowerSalonHours_DoesNotFit()
    {
        // Мастер поставил 10:00–20:00, а салон в этот день работает 12:00–18:00:
        // рамка часов салона подрезает окно (решение #2).
        var salonHours = Week(start: new TimeOnly(12, 0), end: new TimeOnly(18, 0));

        Assert.False(IsAvailable(new TimeOnly(10, 30), salonHours: salonHours));
        Assert.False(IsAvailable(new TimeOnly(17, 45), salonHours: salonHours));
        Assert.True(IsAvailable(new TimeOnly(12, 30), salonHours: salonHours));
    }

    [Fact]
    public void Visit_OverlappingAnActiveBooking_DoesNotFit()
    {
        // Бронь 12:00–12:30 по локальному времени салона; визит в 12:00 пересекается.
        var busy = new[] { new BusyInterval(Local(12, 0), Local(12, 30)) };

        Assert.False(IsAvailable(new TimeOnly(12, 0), busy: busy));
        Assert.False(IsAvailable(new TimeOnly(11, 45), busy: busy));
        Assert.True(IsAvailable(new TimeOnly(12, 30), busy: busy));
    }

    [Fact]
    public void Visit_OverlappingATimeOff_DoesNotFit()
    {
        // Отпуск — не визит: буфер вокруг него не резервируется, пересечение по концу визита.
        var timeOffs = new[] { new TimeOffInterval(Local(12, 0), Local(14, 0)) };

        Assert.False(IsAvailable(new TimeOnly(13, 30), timeOffs: timeOffs));
        Assert.True(IsAvailable(new TimeOnly(14, 0), timeOffs: timeOffs));
    }

    [Fact]
    public void Visit_BeforeAnActiveBooking_FitsOnlyWhenTheBufferDoesNotTouchIt()
    {
        // Бронь 11:00–11:30, визит 10:30–11:00. Без буфера следующий клиент садится
        // встык (11:00), с буфером 15 минут перерыв уже пересекается с бронью:
        // занятость приходит с уже расширенным на буфер концом — как из GetBarberSlotsHandler.
        var busyWithoutBuffer = new[] { new BusyInterval(Local(11, 0), Local(11, 30)) };
        var busyWithBuffer = new[]
        {
            new BusyInterval(Local(11, 0), Local(11, 30).AddMinutes(15))
        };

        Assert.True(IsAvailable(new TimeOnly(10, 30), duration: 30, busy: busyWithoutBuffer));
        Assert.False(IsAvailable(
            new TimeOnly(10, 30),
            duration: 30,
            buffer: 15,
            busy: busyWithBuffer));
    }

    [Fact]
    public void Visit_OfTheSelectedServiceDuration_FitsOnlyWhenTheWholeVisitFits()
    {
        // Окно закрывается в 20:00: 90-минутный визит в 18:30 успевает, в 18:31 — нет.
        Assert.True(IsAvailable(new TimeOnly(18, 30), duration: 90));
        Assert.False(IsAvailable(new TimeOnly(18, 31), duration: 90));
    }

    [Fact]
    public void Visit_BufferMustFitBeforeClosing()
    {
        // Буфер входит в правый стык окна: 30 минут + 15 минут в 19:30 уже не помещаются.
        Assert.True(IsAvailable(new TimeOnly(19, 30), buffer: 0));
        Assert.False(IsAvailable(new TimeOnly(19, 30), buffer: 15));
    }

    [Fact]
    public void PastVisit_DoesNotFit()
    {
        // «Сейчас» — ровно 12:00 по локальному времени салона: старт обязан быть строго позже.
        var now = Local(12, 0);

        Assert.False(IsAvailable(new TimeOnly(12, 0), now: now));
        Assert.False(IsAvailable(new TimeOnly(11, 59), now: now));
        Assert.True(IsAvailable(new TimeOnly(12, 1), now: now));
    }

    [Fact]
    public void Visit_InsideTheDstGap_DoesNotFit()
    {
        // 29.03.2026 в Europe/Berlin 02:00–03:00 не существует: локальное время
        // в UTC не переводится, поэтому такой визит недоступен, а не «сдвигается» на час.
        var date = new DateOnly(2026, 3, 29);
        var salonHours = Week(start: TimeOnly.MinValue, end: new TimeOnly(6, 0));
        var beforeTheGap = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.False(IsAvailable(
            new TimeOnly(2, 30),
            date: date,
            start: TimeOnly.MinValue,
            end: new TimeOnly(6, 0),
            salonHours: salonHours,
            now: beforeTheGap));

        Assert.True(IsAvailable(
            new TimeOnly(3, 30),
            date: date,
            start: TimeOnly.MinValue,
            end: new TimeOnly(6, 0),
            salonHours: salonHours,
            now: beforeTheGap));
    }

    private static bool IsAvailable(
        TimeOnly time,
        int duration = 30,
        int buffer = 0,
        DateTimeOffset? now = null,
        IReadOnlyList<TimeOffInterval>? timeOffs = null,
        IReadOnlyList<BusyInterval>? busy = null,
        SalonHoursRow[]? salonHours = null,
        bool isWorkingDay = true,
        TimeOnly? start = null,
        TimeOnly? end = null,
        DateOnly? date = null)
        => BarberSearchAvailability.IsVisitAvailable(
            date ?? Monday,
            time,
            Berlin,
            isWorkingDay,
            start ?? Open,
            end ?? Close,
            salonHours ?? [],
            duration,
            buffer,
            timeOffs ?? [],
            busy ?? [],
            now ?? Now);

    /// <summary>
    /// Полная неделя часов салона: рамка применяется только к набору из семи строк.
    /// </summary>
    private static SalonHoursRow[] Week(
        TimeOnly? start = null,
        TimeOnly? end = null,
        bool isDayOff = false)
        => Enum.GetValues<DayOfWeek>()
            .Select(day => new SalonHoursRow(
                day,
                isDayOff,
                start ?? Open,
                end ?? Close))
            .ToArray();

    /// <summary>Локальное время понедельника в UTC: в декабре Берлин — UTC+1.</summary>
    private static DateTimeOffset Local(int hour, int minute)
        => SalonTimeZone.ToUtc(Monday.ToDateTime(new TimeOnly(hour, minute)), Berlin)!.Value;

    private static TimeZoneInfo ResolveBerlin()
    {
        Assert.True(
            SalonTimeZone.TryResolve("Europe/Berlin", out var timeZone),
            "The Europe/Berlin time zone must be resolvable on the test host.");

        return timeZone;
    }
}
