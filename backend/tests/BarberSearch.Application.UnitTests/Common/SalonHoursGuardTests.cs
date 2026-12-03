using System.Reflection;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Salons;
using BarberSearch.Domain.WorkingSchedules;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests.Common;

/// <summary>
/// Хранитель рамки часов салона: жёсткий и мягкий режимы, границы, выходной салона
/// и кривой набор дней. Ни базы, ни обработчиков здесь нет — только чистые функции.
/// </summary>
public class SalonHoursGuardTests
{
    private static readonly DayOfWeek[] WEEK_ORDER =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday
    ];

    [Fact]
    public void Check_ScheduleInsideSalonHours_ReturnsNull()
    {
        var salon = CreateSalon(FullWeek(10, 20));
        var days = FullWeek(11, 19);

        Assert.Null(SalonHoursGuard.Check(salon.Kind, days, salon.WorkingHours));
    }

    [Fact]
    public void Check_ScheduleExactlyOnSalonBoundaries_ReturnsNull()
    {
        var salon = CreateSalon(FullWeek(10, 20));
        var days = FullWeek(10, 20);

        // Касание границ — норма: визит до закрытия не выходит за рамку.
        Assert.Null(SalonHoursGuard.Check(salon.Kind, days, salon.WorkingHours));
    }

    [Fact]
    public void Check_ScheduleStartsBeforeSalonOpening_ReturnsConflict()
    {
        var salon = CreateSalon(FullWeek(10, 20));
        var days = Week(
            start: new TimeOnly(11, 0),
            end: new TimeOnly(20, 0),
            Day(DayOfWeek.Tuesday, startHour: 9, endHour: 20));

        var failure = SalonHoursGuard.Check(salon.Kind, days, salon.WorkingHours);

        var error = Assert.Single(Assert.IsType<Failure>(failure).Errors);
        Assert.Equal(ApiErrorCodes.Schedule.OutsideSalonHours, error.Code);
        Assert.Equal(ErrorType.CONFLICT, error.Type);
        Assert.Equal("days", error.InvalidField);
        Assert.Equal(
            "Tuesday 09:00–20:00 is outside the salon hours 10:00–20:00.",
            error.Message);
    }

    [Fact]
    public void Check_ScheduleEndsAfterSalonClosing_ReturnsConflict()
    {
        var salon = CreateSalon(FullWeek(10, 20));
        var days = Week(
            start: new TimeOnly(10, 0),
            end: new TimeOnly(20, 0),
            Day(DayOfWeek.Friday, startHour: 10, endHour: 21));

        var failure = SalonHoursGuard.Check(salon.Kind, days, salon.WorkingHours);

        var error = Assert.Single(Assert.IsType<Failure>(failure).Errors);
        Assert.Equal(ApiErrorCodes.Schedule.OutsideSalonHours, error.Code);
        Assert.Equal(ErrorType.CONFLICT, error.Type);
        Assert.Equal(
            "Friday 10:00–21:00 is outside the salon hours 10:00–20:00.",
            error.Message);
    }

    [Fact]
    public void Check_SalonDayOffWhileBarberWorks_ReturnsConflict()
    {
        var salon = CreateSalon(Week(
            start: new TimeOnly(10, 0),
            end: new TimeOnly(20, 0),
            DayOff(DayOfWeek.Friday)));
        var days = FullWeek(10, 20);

        var failure = SalonHoursGuard.Check(salon.Kind, days, salon.WorkingHours);

        var error = Assert.Single(Assert.IsType<Failure>(failure).Errors);
        Assert.Equal(ApiErrorCodes.Schedule.OutsideSalonHours, error.Code);
        Assert.Equal(ErrorType.CONFLICT, error.Type);
        Assert.Equal("Friday is a day off in the salon.", error.Message);
    }

    [Fact]
    public void Check_SeveralOutsideDays_ListsEveryDayAndBothRanges()
    {
        var salon = CreateSalon(Week(
            start: new TimeOnly(10, 0),
            end: new TimeOnly(20, 0),
            DayOff(DayOfWeek.Tuesday)));
        var days = Week(
            start: new TimeOnly(10, 0),
            end: new TimeOnly(20, 0),
            Day(DayOfWeek.Monday, startHour: 10, endHour: 21),
            Day(DayOfWeek.Tuesday, startHour: 10, endHour: 18));

        var failure = SalonHoursGuard.Check(salon.Kind, days, salon.WorkingHours);

        var error = Assert.Single(Assert.IsType<Failure>(failure).Errors);
        Assert.Equal(
            "Monday 10:00–21:00 is outside the salon hours 10:00–20:00; "
            + "Tuesday is a day off in the salon.",
            error.Message);
    }

    [Theory]
    [InlineData(PlaceKind.SoloStudio)]
    [InlineData(PlaceKind.Home)]
    [InlineData(PlaceKind.Mobile)]
    public void Check_SoftKinds_IgnoresTheFrame(PlaceKind kind)
    {
        var salon = CreateSalon(FullWeek(10, 20), kind);
        var days = Week(
            start: new TimeOnly(10, 0),
            end: new TimeOnly(20, 0),
            Day(DayOfWeek.Friday, startHour: 22, endHour: 23));

        Assert.Null(SalonHoursGuard.Check(kind, days, salon.WorkingHours));
    }

    [Theory]
    [InlineData(PlaceKind.Salon)]
    [InlineData(PlaceKind.RentalStudio)]
    public void Check_HardKinds_StayStrict(PlaceKind kind)
    {
        var salon = CreateSalon(FullWeek(10, 20), kind);
        var days = FullWeek(9, 20);

        Assert.NotNull(SalonHoursGuard.Check(kind, days, salon.WorkingHours));
    }

    [Fact]
    public void Check_SalonHoursNotSet_ReturnsNull()
    {
        var salon = CreateSalon();

        Assert.Empty(salon.WorkingHours);
        Assert.Null(SalonHoursGuard.Check(salon.Kind, FullWeek(8, 23), salon.WorkingHours));
    }

    [Fact]
    public void Check_CorruptedSalonHoursCount_IsReadAsNotSet()
    {
        var salon = CreateSalon(FullWeek(10, 20));
        RemoveWorkingHour(salon, DayOfWeek.Friday);

        // Шесть строк — повреждённые данные: рамки нет, ограничивать мастеров нельзя.
        Assert.Equal(6, salon.WorkingHours.Count);
        Assert.Null(SalonHoursGuard.Check(PlaceKind.Salon, FullWeek(8, 23), salon.WorkingHours));
        Assert.Empty(SalonHoursGuard.FindOutsideDays(FullWeek(8, 23), salon.WorkingHours));
    }

    [Fact]
    public void Check_SingleDayOutsideTheFrame_ReturnsConflict()
    {
        var salon = CreateSalon(FullWeek(10, 20));

        // Добавление одного дня недели: набор из одного дня — валидный запрос и проверяется.
        var day = new WorkingDaySchedule(
            DayOfWeek.Tuesday,
            IsDayOff: false,
            new TimeOnly(10, 0),
            new TimeOnly(21, 0));

        var failure = SalonHoursGuard.Check(PlaceKind.Salon, [day], salon.WorkingHours);

        var error = Assert.Single(Assert.IsType<Failure>(failure).Errors);
        Assert.Equal(ApiErrorCodes.Schedule.OutsideSalonHours, error.Code);
        Assert.Equal(ErrorType.CONFLICT, error.Type);
        Assert.Equal("days", error.InvalidField);
        Assert.Equal(
            "Tuesday 10:00–21:00 is outside the salon hours 10:00–20:00.",
            error.Message);
    }

    [Fact]
    public void Check_SingleDayInsideTheFrame_ReturnsNull()
    {
        var salon = CreateSalon(FullWeek(10, 20));
        var day = new WorkingDaySchedule(
            DayOfWeek.Tuesday,
            IsDayOff: false,
            new TimeOnly(10, 0),
            new TimeOnly(20, 0));

        Assert.Null(SalonHoursGuard.Check(PlaceKind.Salon, [day], salon.WorkingHours));
    }

    [Fact]
    public void Check_SingleDayOnSalonDayOff_ReturnsConflict()
    {
        var salon = CreateSalon(Week(
            start: new TimeOnly(10, 0),
            end: new TimeOnly(20, 0),
            DayOff(DayOfWeek.Friday)));
        var friday = Day(DayOfWeek.Friday, startHour: 10, endHour: 18);

        var failure = SalonHoursGuard.Check(PlaceKind.Salon, [friday], salon.WorkingHours);

        var error = Assert.Single(Assert.IsType<Failure>(failure).Errors);
        Assert.Equal("Friday is a day off in the salon.", error.Message);
    }

    [Fact]
    public void Check_DuplicateDay_ReturnsNull()
    {
        var salon = CreateSalon(FullWeek(10, 20));

        // Семь дней, но понедельник повторяется, а воскресенья нет: невалидный запрос.
        var duplicated = FullWeek(10, 20);
        duplicated[^1] = duplicated[0];

        Assert.Equal(7, duplicated.Length);
        Assert.Null(SalonHoursGuard.Check(salon.Kind, duplicated, salon.WorkingHours));
    }

    [Fact]
    public void Check_BrokenDaySet_ReturnsNull()
    {
        var salon = CreateSalon(FullWeek(10, 20));

        // Шесть дней вместо семи: такой запрос вернёт 400 домен, а не 409 гард.
        var sixDays = FullWeek(11, 19)[..6];

        // Восемь дней — тоже невалидный набор.
        var eightDays = FullWeek(11, 19).Append(Day(DayOfWeek.Monday, startHour: 11, endHour: 12)).ToArray();

        // Рабочий день с концом не позже начала — тоже невалидный запрос.
        var invertedDay = Week(
            start: new TimeOnly(11, 0),
            end: new TimeOnly(19, 0),
            new WorkingDaySchedule(
                DayOfWeek.Wednesday,
                IsDayOff: false,
                new TimeOnly(19, 0),
                new TimeOnly(11, 0)));

        Assert.Null(SalonHoursGuard.Check(salon.Kind, sixDays, salon.WorkingHours));
        Assert.Null(SalonHoursGuard.Check(salon.Kind, eightDays, salon.WorkingHours));
        Assert.Null(SalonHoursGuard.Check(salon.Kind, invertedDay, salon.WorkingHours));
    }

    [Fact]
    public void Check_NoDays_ReturnsNull()
    {
        var salon = CreateSalon(FullWeek(10, 20));

        // Пустой набор — невалидный запрос, а не «график без дней».
        Assert.Null(SalonHoursGuard.Check(salon.Kind, [], salon.WorkingHours));
    }

    [Fact]
    public void FindOutsideDays_ReturnsTheExactDaysInWeekOrder()
    {
        var salon = CreateSalon(
        [
            Day(DayOfWeek.Monday, startHour: 10, endHour: 20),
            DayOff(DayOfWeek.Tuesday),
            Day(DayOfWeek.Wednesday, startHour: 10, endHour: 20),
            Day(DayOfWeek.Thursday, startHour: 10, endHour: 20),
            Day(DayOfWeek.Friday, startHour: 10, endHour: 20),
            Day(DayOfWeek.Saturday, startHour: 10, endHour: 18),
            Day(DayOfWeek.Sunday, startHour: 10, endHour: 18)
        ]);

        var days = Week(
            start: new TimeOnly(11, 0),
            end: new TimeOnly(17, 0),
            Day(DayOfWeek.Monday, startHour: 9, endHour: 20),
            Day(DayOfWeek.Tuesday, startHour: 10, endHour: 18),
            Day(DayOfWeek.Wednesday, startHour: 10, endHour: 21),
            Day(DayOfWeek.Thursday, startHour: 10, endHour: 20),
            DayOff(DayOfWeek.Saturday),
            Day(DayOfWeek.Sunday, startHour: 10, endHour: 19));

        var outsideDays = SalonHoursGuard.FindOutsideDays(days, salon.WorkingHours);

        Assert.Equal(
            [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Sunday],
            outsideDays);
    }

    [Fact]
    public void FindOutsideDays_TouchingBoundaries_ReturnsEmpty()
    {
        var salon = CreateSalon(FullWeek(10, 20));
        var days = FullWeek(10, 20);

        Assert.Empty(SalonHoursGuard.FindOutsideDays(days, salon.WorkingHours));
    }

    [Fact]
    public void FindOutsideDays_SalonHoursNotSet_ReturnsEmpty()
    {
        var salon = CreateSalon();

        Assert.Empty(SalonHoursGuard.FindOutsideDays(FullWeek(8, 23), salon.WorkingHours));
    }

    /// <summary>
    /// Создаёт салон с часами; пустой набор дней — «часы не заданы».
    /// </summary>
    private static Salon CreateSalon(
        WorkingDaySchedule[]? hours = null,
        PlaceKind kind = PlaceKind.Salon)
    {
        var result = Salon.Create(
            name: "Салон",
            address: "ул. Ленина, 1",
            city: "Екатеринбург",
            country: "Россия",
            timeZoneId: "Asia/Yekaterinburg",
            latitude: 56.8389,
            longitude: 60.6057,
            kind: kind,
            isListed: kind is not (PlaceKind.Home or PlaceKind.Mobile));

        Assert.True(result.IsSuccess);

        if (hours is not null)
        {
            Assert.True(result.Value.ReplaceWorkingHours(hours).IsSuccess);
        }

        return result.Value;
    }

    /// <summary>
    /// Семь дней с одинаковой вилкой; переданные дни заменяют шаблон по дню недели.
    /// </summary>
    private static WorkingDaySchedule[] Week(
        TimeOnly start,
        TimeOnly end,
        params WorkingDaySchedule[] overrides)
        => WEEK_ORDER
            .Select(day => overrides.FirstOrDefault(candidate => candidate.DayOfWeek == day)
                           ?? new WorkingDaySchedule(day, IsDayOff: false, start, end))
            .ToArray();

    private static WorkingDaySchedule[] FullWeek(int startHour, int endHour)
        => Week(new TimeOnly(startHour, 0), new TimeOnly(endHour, 0));

    private static WorkingDaySchedule Day(DayOfWeek day, int startHour, int endHour)
        => new(day, IsDayOff: false, new TimeOnly(startHour, 0), new TimeOnly(endHour, 0));

    private static WorkingDaySchedule DayOff(DayOfWeek day)
        => new(day, IsDayOff: true, TimeOnly.MinValue, TimeOnly.MinValue);

    /// <summary>
    /// Убирает строку часов из агрегата в обход домена: публичного способа получить
    /// повреждённый набор нет, а повреждённые данные нужно проверить.
    /// </summary>
    private static void RemoveWorkingHour(Salon salon, DayOfWeek day)
    {
        var field = typeof(Salon).GetField(
            "_workingHours",
            BindingFlags.NonPublic | BindingFlags.Instance);

        Assert.NotNull(field);

        var hours = Assert.IsType<List<SalonWorkingHours>>(field.GetValue(salon));
        hours.RemoveAll(row => row.DayOfWeek == day);
    }
}
