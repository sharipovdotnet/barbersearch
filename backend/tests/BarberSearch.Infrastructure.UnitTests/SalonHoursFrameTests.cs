using BarberSearch.Infrastructure.Postgresql.Repositories;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Рамка часов салона над окном дня мастера: чистая функция, без базы.
/// </summary>
/// <remarks>
/// <see cref="BarberProfileRepository.GetSlotContextAsync"/> не вызывается напрямую: этот
/// проект не подключается к PostgreSQL. Поэтому расчёт рамки вынесен в
/// <see cref="SalonHoursFrame"/> и проверяется здесь; репозиторий только читает строки
/// и передаёт их в helper. Трансляцию запроса часов проверяет
/// <see cref="SalonHoursQueryTests"/> через <c>ToQueryString()</c>.
/// </remarks>
public class SalonHoursFrameTests
{
    private static readonly TimeOnly Nine = new(9, 0);
    private static readonly TimeOnly Ten = new(10, 0);
    private static readonly TimeOnly Eleven = new(11, 0);
    private static readonly TimeOnly Twelve = new(12, 0);
    private static readonly TimeOnly Thirteen = new(13, 0);
    private static readonly TimeOnly Nineteen = new(19, 0);
    private static readonly TimeOnly Twenty = new(20, 0);
    private static readonly TimeOnly TwentyOne = new(21, 0);

    private static readonly DayOfWeek[] Week =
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
    public void Apply_WhenSalonClosesBeforeBarber_CutsEndTime()
    {
        // Мастер поставил «до 21:00», салон закрывается в 20:00: продаётся только до 20:00.
        var frame = SalonHoursFrame.Apply(
            DayOfWeek.Monday,
            true,
            Ten,
            TwentyOne,
            FullWeek(Ten, Twenty));

        Assert.Equal(SalonHoursFrameOutcome.Applied, frame.Outcome);
        Assert.True(frame.IsWorkingDay);
        Assert.Equal(Ten, frame.StartTime);
        Assert.Equal(Twenty, frame.EndTime);
    }

    [Fact]
    public void Apply_WhenSalonOpensAfterBarber_CutsStartTime()
    {
        var frame = SalonHoursFrame.Apply(
            DayOfWeek.Monday,
            true,
            Nine,
            Twenty,
            FullWeek(Ten, Twenty));

        Assert.Equal(SalonHoursFrameOutcome.Applied, frame.Outcome);
        Assert.True(frame.IsWorkingDay);
        Assert.Equal(Ten, frame.StartTime);
        Assert.Equal(Twenty, frame.EndTime);
    }

    [Fact]
    public void Apply_WhenBarberWindowExceedsBothSides_ClipsBoth()
    {
        var frame = SalonHoursFrame.Apply(
            DayOfWeek.Monday,
            true,
            Nine,
            TwentyOne,
            FullWeek(Ten, Twenty));

        Assert.Equal(SalonHoursFrameOutcome.Applied, frame.Outcome);
        Assert.Equal(Ten, frame.StartTime);
        Assert.Equal(Twenty, frame.EndTime);
    }

    [Fact]
    public void Apply_WhenBarberInsideFrame_KeepsWindow()
    {
        var frame = SalonHoursFrame.Apply(
            DayOfWeek.Monday,
            true,
            Eleven,
            Nineteen,
            FullWeek(Ten, Twenty));

        Assert.Equal(SalonHoursFrameOutcome.Applied, frame.Outcome);
        Assert.True(frame.IsWorkingDay);
        Assert.Equal(Eleven, frame.StartTime);
        Assert.Equal(Nineteen, frame.EndTime);
    }

    [Fact]
    public void Apply_WhenBarberEndsExactlyAtClose_KeepsWindow()
    {
        // Касание границ не нарушение: визит, заканчивающийся ровно в закрытие, — норма.
        var frame = SalonHoursFrame.Apply(
            DayOfWeek.Monday,
            true,
            Ten,
            Twenty,
            FullWeek(Ten, Twenty));

        Assert.Equal(SalonHoursFrameOutcome.Applied, frame.Outcome);
        Assert.True(frame.IsWorkingDay);
        Assert.Equal(Ten, frame.StartTime);
        Assert.Equal(Twenty, frame.EndTime);
    }

    [Fact]
    public void Apply_WhenSalonDayIsOff_ReturnsNotWorkingDay()
    {
        var frame = SalonHoursFrame.Apply(
            DayOfWeek.Monday,
            true,
            Ten,
            TwentyOne,
            FullWeek(Ten, Twenty, dayOff: DayOfWeek.Monday));

        Assert.Equal(SalonHoursFrameOutcome.DayOff, frame.Outcome);
        Assert.False(frame.IsWorkingDay);
    }

    [Fact]
    public void Apply_WhenAnotherDayIsDayOff_StillAppliesFrame()
    {
        // Выходной салона в воскресенье не должен отменять понедельник мастера.
        var frame = SalonHoursFrame.Apply(
            DayOfWeek.Monday,
            true,
            Ten,
            TwentyOne,
            FullWeek(Ten, Twenty, dayOff: DayOfWeek.Sunday));

        Assert.Equal(SalonHoursFrameOutcome.Applied, frame.Outcome);
        Assert.True(frame.IsWorkingDay);
        Assert.Equal(Twenty, frame.EndTime);
    }

    [Fact]
    public void Apply_WhenSalonHoursAreNotConfigured_KeepsBarberWindow()
    {
        // Обратная совместимость: ноль строк — «не задано», окно мастера не меняется.
        var frame = SalonHoursFrame.Apply(
            DayOfWeek.Monday,
            true,
            Ten,
            TwentyOne,
            Array.Empty<SalonHoursRow>());

        Assert.Equal(SalonHoursFrameOutcome.NotConfigured, frame.Outcome);
        Assert.True(frame.IsWorkingDay);
        Assert.Equal(Ten, frame.StartTime);
        Assert.Equal(TwentyOne, frame.EndTime);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)]
    [InlineData(8)]
    public void Apply_WhenSalonHoursRowCountIsCorrupted_KeepsBarberWindow(int rowCount)
    {
        // Решение #1: набор не из нуля и не из семи строк — повреждённые данные,
        // читаются как «не задано»; слоты из-за дырки в справочнике не блокируем.
        var frame = SalonHoursFrame.Apply(
            DayOfWeek.Monday,
            true,
            Ten,
            TwentyOne,
            Rows(rowCount, Ten, Twenty));

        Assert.Equal(SalonHoursFrameOutcome.Corrupted, frame.Outcome);
        Assert.True(frame.IsWorkingDay);
        Assert.Equal(Ten, frame.StartTime);
        Assert.Equal(TwentyOne, frame.EndTime);
    }

    [Fact]
    public void Apply_WhenSevenRowsButDayIsMissing_KeepsBarberWindow()
    {
        // Семь строк, но понедельника нет (вторник продублирован): не ограничиваем.
        var mondayMissing = FullWeek(Ten, Twenty)
            .Where(row => row.DayOfWeek != DayOfWeek.Monday)
            .Append(new SalonHoursRow(DayOfWeek.Tuesday, false, Ten, Twenty))
            .ToArray();

        var frame = SalonHoursFrame.Apply(
            DayOfWeek.Monday,
            true,
            Ten,
            TwentyOne,
            mondayMissing);

        Assert.Equal(SalonHoursFrameOutcome.DayMissing, frame.Outcome);
        Assert.True(frame.IsWorkingDay);
        Assert.Equal(Ten, frame.StartTime);
        Assert.Equal(TwentyOne, frame.EndTime);
    }

    [Fact]
    public void Apply_WhenWindowDoesNotIntersectSalonHours_ReturnsNotWorkingDay()
    {
        // Мастер работает 13:00–18:00, салон 10:00–12:00: пересечения нет — дня нет.
        var frame = SalonHoursFrame.Apply(
            DayOfWeek.Monday,
            true,
            Thirteen,
            Nineteen,
            FullWeek(Ten, Twelve));

        Assert.Equal(SalonHoursFrameOutcome.NoOverlap, frame.Outcome);
        Assert.False(frame.IsWorkingDay);
    }

    [Fact]
    public void Apply_WhenBarberIsAlreadyOff_KeepsWindow()
    {
        var frame = SalonHoursFrame.Apply(
            DayOfWeek.Monday,
            false,
            TimeOnly.MinValue,
            TimeOnly.MinValue,
            FullWeek(Ten, Twenty));

        Assert.Equal(SalonHoursFrameOutcome.NotWorkingDay, frame.Outcome);
        Assert.False(frame.IsWorkingDay);
        Assert.Equal(TimeOnly.MinValue, frame.StartTime);
        Assert.Equal(TimeOnly.MinValue, frame.EndTime);
    }

    [Fact]
    public void ToScheduleDays_WhenFullWeek_ReturnsMondayToSunday()
    {
        var rows = FullWeek(Ten, Twenty, dayOff: DayOfWeek.Sunday)
            .OrderByDescending(row => row.DayOfWeek)
            .ToArray();

        var days = SalonHoursFrame.ToScheduleDays(rows);

        Assert.NotNull(days);
        Assert.Equal(7, days.Count);
        Assert.Equal(Week, days.Select(day => day.DayOfWeek).ToArray());

        var monday = days[0];
        Assert.False(monday.IsDayOff);
        Assert.Equal(Ten, monday.StartTime);
        Assert.Equal(Twenty, monday.EndTime);

        var sunday = days[6];
        Assert.True(sunday.IsDayOff);
        Assert.Equal(TimeOnly.MinValue, sunday.StartTime);
    }

    [Fact]
    public void ToScheduleDays_WhenNoRows_ReturnsNull()
    {
        Assert.Null(SalonHoursFrame.ToScheduleDays(Array.Empty<SalonHoursRow>()));
    }

    [Fact]
    public void ToScheduleDays_WhenRowCountIsCorrupted_ReturnsNull()
    {
        Assert.Null(SalonHoursFrame.ToScheduleDays(Rows(3, Ten, Twenty)));
    }

    [Fact]
    public void ToScheduleDays_WhenWeekHasHole_ReturnsNull()
    {
        var mondayMissing = FullWeek(Ten, Twenty)
            .Where(row => row.DayOfWeek != DayOfWeek.Monday)
            .Append(new SalonHoursRow(DayOfWeek.Tuesday, false, Ten, Twenty))
            .ToArray();

        Assert.Null(SalonHoursFrame.ToScheduleDays(mondayMissing));
    }

    /// <summary>
    /// Полная неделя с одинаковой вилкой; <paramref name="dayOff"/> — выходной салона.
    /// </summary>
    private static SalonHoursRow[] FullWeek(
        TimeOnly start,
        TimeOnly end,
        DayOfWeek? dayOff = null)
        => Week
            .Select(day => new SalonHoursRow(
                day,
                day == dayOff,
                day == dayOff ? TimeOnly.MinValue : start,
                day == dayOff ? TimeOnly.MinValue : end))
            .ToArray();

    /// <summary>
    /// Набор из произвольного числа строк: дни недели повторяются по кругу.
    /// </summary>
    private static SalonHoursRow[] Rows(int count, TimeOnly start, TimeOnly end)
        => Enumerable
            .Range(0, count)
            .Select(index => new SalonHoursRow(Week[index % Week.Length], false, start, end))
            .ToArray();
}
