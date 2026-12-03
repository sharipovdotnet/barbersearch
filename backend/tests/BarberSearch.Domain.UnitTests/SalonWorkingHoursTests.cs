using BarberSearch.Domain.Salons;
using BarberSearch.Domain.WorkingSchedules;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Часы работы салона: семь строк по дням недели как рамка для графиков мастеров.
/// </summary>
/// <remarks>
/// Ноль строк — «не задано» (ограничений нет), семь строк — рамка задана, другое количество —
/// повреждённые данные и не сохраняется. Замена часов обновляет существующие строки по дню
/// недели, поэтому идентификаторы стабильны и повторная запись не плодит дубликаты. Часы
/// не трогают состояние салона: модерацию, видимость, вид места и владельца.
/// </remarks>
public class SalonWorkingHoursTests
{
    [Fact]
    public void ReplaceWorkingHours_StoresExactTimes()
    {
        var salon = CreateSalon();
        List<WorkingDaySchedule> days =
        [
            Work(DayOfWeek.Monday, 9, 18),
            Work(DayOfWeek.Tuesday, 10, 20),
            Work(DayOfWeek.Wednesday, 11, 19),
            Off(DayOfWeek.Thursday),
            Work(DayOfWeek.Friday, 8, 22),
            Off(DayOfWeek.Saturday),
            Off(DayOfWeek.Sunday)
        ];

        var result = salon.ReplaceWorkingHours(days);

        Assert.True(result.IsSuccess);
        Assert.True(salon.HasWorkingHours);
        Assert.Equal(7, salon.WorkingHours.Count);

        foreach (var expected in days)
        {
            var stored = Assert.Single(
                salon.WorkingHours,
                hours => hours.DayOfWeek == expected.DayOfWeek);
            Assert.Equal(expected.IsDayOff, stored.IsDayOff);
            Assert.Equal(expected.StartTime, stored.StartTime);
            Assert.Equal(expected.EndTime, stored.EndTime);
        }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void ReplaceWorkingHours_RequiresExactlySevenDays(int dayCount)
    {
        var salon = CreateSalon();
        // Восьмой день недели можно передать только повтором существующего: тогда, кроме
        // ошибки количества, придёт и duplicateDay. Проверяем именно количество.
        IReadOnlyList<WorkingDaySchedule> days = dayCount < 7
            ? [.. WorkingWeek().Take(dayCount)]
            : [.. WorkingWeek(), Work(DayOfWeek.Monday, 10, 20)];

        var result = salon.ReplaceWorkingHours(days);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.VALIDATION, result.Error.Errors[0].Type);
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "salon.replaceWorkingHours.days");
        Assert.False(salon.HasWorkingHours);
        Assert.Empty(salon.WorkingHours);
    }

    [Fact]
    public void ReplaceWorkingHours_RejectsDuplicateDay()
    {
        var salon = CreateSalon();

        var result = salon.ReplaceWorkingHours(
        [
            Work(DayOfWeek.Monday, 10, 20),
            Work(DayOfWeek.Tuesday, 10, 20),
            Work(DayOfWeek.Wednesday, 10, 20),
            Work(DayOfWeek.Thursday, 10, 20),
            Work(DayOfWeek.Friday, 10, 20),
            Work(DayOfWeek.Saturday, 10, 20),
            Work(DayOfWeek.Saturday, 11, 19)
        ]);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.VALIDATION, result.Error.Errors[0].Type);
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "salon.replaceWorkingHours.duplicateDay");
        Assert.False(salon.HasWorkingHours);
        Assert.Empty(salon.WorkingHours);
    }

    [Theory]
    [InlineData(18, 9)]
    [InlineData(10, 10)]
    public void ReplaceWorkingHours_RejectsEndNotAfterStart(int startHour, int endHour)
    {
        var salon = CreateSalon();
        var days = WorkingWeek()
            .Select(day => day.DayOfWeek == DayOfWeek.Monday
                ? Work(DayOfWeek.Monday, startHour, endHour)
                : day)
            .ToList();

        var result = salon.ReplaceWorkingHours(days);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.VALIDATION, result.Error.Errors[0].Type);
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "salon.replaceWorkingHours.timeRange");
        Assert.False(salon.HasWorkingHours);
        Assert.Empty(salon.WorkingHours);
    }

    [Fact]
    public void ReplaceWorkingHours_DayOffIgnoresTimes()
    {
        var salon = CreateSalon();
        // Время выходного перевёрнуто (конец раньше начала): для рабочего дня это была бы
        // ошибка timeRange, но у выходного время не значимо и должно обнулиться.
        var days = WorkingWeek()
            .Select(day => day.DayOfWeek == DayOfWeek.Tuesday
                ? new WorkingDaySchedule(
                    DayOfWeek.Tuesday,
                    true,
                    new TimeOnly(22, 0),
                    new TimeOnly(2, 0))
                : day)
            .ToList();

        var result = salon.ReplaceWorkingHours(days);

        Assert.True(result.IsSuccess);
        var tuesday = Assert.Single(
            salon.WorkingHours,
            hours => hours.DayOfWeek == DayOfWeek.Tuesday);
        Assert.True(tuesday.IsDayOff);
        Assert.Equal(TimeOnly.MinValue, tuesday.StartTime);
        Assert.Equal(TimeOnly.MinValue, tuesday.EndTime);
    }

    [Fact]
    public void ReplaceWorkingHours_TwiceKeepsRowIdsAndUpdatesValues()
    {
        var salon = CreateSalon();
        Assert.True(salon.ReplaceWorkingHours(WorkingWeek()).IsSuccess);
        var ids = salon.WorkingHours.ToDictionary(
            hours => hours.DayOfWeek,
            hours => hours.Id);

        var result = salon.ReplaceWorkingHours(
        [
            Work(DayOfWeek.Monday, 11, 19),
            new WorkingDaySchedule(
                DayOfWeek.Tuesday,
                true,
                new TimeOnly(22, 0),
                new TimeOnly(2, 0)),
            Work(DayOfWeek.Wednesday, 12, 16),
            Off(DayOfWeek.Thursday),
            Off(DayOfWeek.Friday),
            Off(DayOfWeek.Saturday),
            Off(DayOfWeek.Sunday)
        ]);

        Assert.True(result.IsSuccess);
        Assert.Equal(7, salon.WorkingHours.Count);
        Assert.Equal(7, salon.WorkingHours.Select(hours => hours.Id).Distinct().Count());

        foreach (var (day, id) in ids)
        {
            Assert.Equal(
                id,
                Assert.Single(
                    salon.WorkingHours,
                    hours => hours.DayOfWeek == day).Id);
        }

        var monday = Assert.Single(
            salon.WorkingHours,
            hours => hours.DayOfWeek == DayOfWeek.Monday);
        Assert.False(monday.IsDayOff);
        Assert.Equal(new TimeOnly(11, 0), monday.StartTime);
        Assert.Equal(new TimeOnly(19, 0), monday.EndTime);

        var tuesday = Assert.Single(
            salon.WorkingHours,
            hours => hours.DayOfWeek == DayOfWeek.Tuesday);
        Assert.True(tuesday.IsDayOff);
        Assert.Equal(TimeOnly.MinValue, tuesday.StartTime);

        var wednesday = Assert.Single(
            salon.WorkingHours,
            hours => hours.DayOfWeek == DayOfWeek.Wednesday);
        Assert.False(wednesday.IsDayOff);
        Assert.Equal(new TimeOnly(12, 0), wednesday.StartTime);
        Assert.Equal(new TimeOnly(16, 0), wednesday.EndTime);
    }

    [Fact]
    public void ClearWorkingHours_EmptiesTheCollection()
    {
        var salon = CreateSalon();
        Assert.True(salon.ReplaceWorkingHours(WorkingWeek()).IsSuccess);
        Assert.True(salon.HasWorkingHours);

        var result = salon.ClearWorkingHours();

        Assert.True(result.IsSuccess);
        Assert.False(salon.HasWorkingHours);
        Assert.Empty(salon.WorkingHours);
    }

    [Fact]
    public void WorkingHours_DoNotChangeSalonState()
    {
        var ownerUserId = Guid.CreateVersion7();
        var salon = Salon.SubmitByOwner(
            ownerUserId,
            "Owner Rental Studio",
            "Tverskaya 1",
            "Moscow",
            "RU",
            "Europe/Moscow",
            55.7558,
            37.6173,
            kind: PlaceKind.RentalStudio).Value;
        Assert.Equal(SalonModerationStatus.Pending, salon.ModerationStatus);
        Assert.False(salon.IsActive);

        Assert.True(salon.ReplaceWorkingHours(WorkingWeek()).IsSuccess);

        Assert.Equal(SalonModerationStatus.Pending, salon.ModerationStatus);
        Assert.False(salon.IsActive);
        Assert.Equal(PlaceKind.RentalStudio, salon.Kind);
        Assert.Equal(ownerUserId, salon.OwnerUserId);

        Assert.True(salon.ClearWorkingHours().IsSuccess);

        Assert.Equal(SalonModerationStatus.Pending, salon.ModerationStatus);
        Assert.False(salon.IsActive);
        Assert.Equal(PlaceKind.RentalStudio, salon.Kind);
        Assert.Equal(ownerUserId, salon.OwnerUserId);
    }

    private static Salon CreateSalon()
        => Salon.Create(
            "Working Hours Salon",
            "Tverskaya 1",
            "Moscow",
            "RU",
            "Europe/Moscow",
            55.7558,
            37.6173).Value;

    private static WorkingDaySchedule Work(DayOfWeek day, int startHour, int endHour)
        => new(day, false, new TimeOnly(startHour, 0), new TimeOnly(endHour, 0));

    private static WorkingDaySchedule Off(DayOfWeek day)
        => new(day, true, TimeOnly.MinValue, TimeOnly.MinValue);

    private static IReadOnlyList<WorkingDaySchedule> WorkingWeek()
        =>
        [
            Work(DayOfWeek.Monday, 9, 18),
            Work(DayOfWeek.Tuesday, 9, 18),
            Work(DayOfWeek.Wednesday, 9, 18),
            Work(DayOfWeek.Thursday, 9, 18),
            Work(DayOfWeek.Friday, 9, 18),
            Off(DayOfWeek.Saturday),
            Off(DayOfWeek.Sunday)
        ];
}
