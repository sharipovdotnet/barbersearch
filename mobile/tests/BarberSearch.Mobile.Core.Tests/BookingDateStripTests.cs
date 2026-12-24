using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.ViewModels.Barber;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки полосы дат: окно четырнадцати дней, сдвиг к выбранной дате, границы календаря
/// и подписи месяца, числа и дня недели на обоих языках.
/// </summary>
/// <remarks>
/// Построение полосы чистое и не зависит от MAUI, поэтому проверяется без экрана и сети.
/// Даты зафиксированы, а язык включается через <see cref="Loc"/> на время теста.
/// </remarks>
public sealed class BookingDateStripTests
{
    private static readonly DateOnly Today = new(2026, 11, 15);

    [Fact]
    public void Build_Today_StartsTodayWithFourteenItems()
    {
        var options = BookingDateStrip.Build(Today, Today);

        Assert.Equal(BookingDateStrip.Days, options.Count);
        Assert.Equal(Today, options[0].Date);
        Assert.Equal(Today.AddDays(BookingDateStrip.Days - 1), options[^1].Date);
        Assert.True(options[0].IsSelected);
        Assert.Equal([Today], options.Where(option => option.IsSelected).Select(option => option.Date));
        Assert.All(options, option => Assert.False(option.HasBookings));
    }

    [Fact]
    public void Build_SelectedInsideBaseWindow_KeepsWindowAtToday()
    {
        var selected = Today.AddDays(5);
        var options = BookingDateStrip.Build(Today, selected);

        Assert.Equal(Today, options[0].Date);
        Assert.Equal(selected, options[5].Date);
        Assert.True(options[5].IsSelected);
        Assert.Single(options, option => option.IsSelected);
    }

    [Fact]
    public void Build_SelectedOutsideWindow_StartsTwoDaysBeforeSelection()
    {
        var selected = Today.AddDays(20);
        var options = BookingDateStrip.Build(Today, selected);

        Assert.Equal(BookingDateStrip.Days, options.Count);
        Assert.Equal(Today.AddDays(18), options[0].Date);
        Assert.Equal(selected, options[BookingDateStrip.SelectedPosition].Date);
        Assert.True(options[BookingDateStrip.SelectedPosition].IsSelected);
    }

    [Fact]
    public void Build_SelectedBeforeToday_ClampsToToday()
    {
        var options = BookingDateStrip.Build(Today, Today.AddDays(-3));

        Assert.Equal(Today, options[0].Date);
        Assert.True(options[0].IsSelected);
        Assert.Equal([Today], options.Where(option => option.IsSelected).Select(option => option.Date));
    }

    [Fact]
    public void Build_SelectedAtCalendarMaximum_StartsTwoDaysBeforeSelection()
    {
        var selected = Today.AddDays(BookingDateStrip.CalendarHorizonDays);
        var options = BookingDateStrip.Build(Today, selected);

        Assert.Equal(3, options.Count);
        Assert.Equal(Today.AddDays(88), options[0].Date);
        Assert.Equal(selected, options[BookingDateStrip.SelectedPosition].Date);
        Assert.True(options[BookingDateStrip.SelectedPosition].IsSelected);
        Assert.Equal(selected, options[^1].Date);
    }

    [Fact]
    public void Build_SelectedBeyondCalendar_ClampsToMaximum()
    {
        var maximum = Today.AddDays(BookingDateStrip.CalendarHorizonDays);
        var options = BookingDateStrip.Build(Today, maximum.AddDays(5));

        Assert.Equal(3, options.Count);
        Assert.Equal(maximum, options[BookingDateStrip.SelectedPosition].Date);
        Assert.Equal(maximum, options[^1].Date);
        Assert.True(options[BookingDateStrip.SelectedPosition].IsSelected);
    }

    [Fact]
    public void Build_SelectedNearCalendarMaximum_CapsLengthAtHorizon()
    {
        var selected = Today.AddDays(85);
        var maximum = Today.AddDays(BookingDateStrip.CalendarHorizonDays);
        var options = BookingDateStrip.Build(Today, selected);

        Assert.Equal(8, options.Count);
        Assert.Equal(selected.AddDays(-2), options[0].Date);
        Assert.Equal(selected, options[BookingDateStrip.SelectedPosition].Date);
        Assert.Equal(maximum, options[^1].Date);
        Assert.All(options, option => Assert.True(option.Date <= maximum));
    }

    [Fact]
    public void Build_RussianLabels_UseShortMonthAndUppercaseWeekday()
    {
        using var _ = UseLocale(Locale.Ru);

        var options = BookingDateStrip.Build(Today, Today);
        var sunday = options.Single(option => option.Date == new DateOnly(2026, 11, 15));
        var thursday = options.Single(option => option.Date == new DateOnly(2026, 11, 19));

        Assert.Equal("нояб", sunday.MonthText);
        Assert.Equal("15", sunday.DayText);
        Assert.Equal("ВС", sunday.WeekdayText);
        Assert.Equal("ЧТ", thursday.WeekdayText);
    }

    [Fact]
    public void Build_EnglishLabels_UseUppercaseMonthAndWeekday()
    {
        using var _ = UseLocale(Locale.En);

        var options = BookingDateStrip.Build(Today, Today);
        var thursday = options.Single(option => option.Date == new DateOnly(2026, 11, 19));

        Assert.Equal("NOV", thursday.MonthText);
        Assert.Equal("19", thursday.DayText);
        Assert.Equal("THU", thursday.WeekdayText);
    }

    /// <summary>
    /// Включает язык на время теста и возвращает прежний: <see cref="Loc"/> — модульный.
    /// </summary>
    /// <param name="locale">Язык теста.</param>
    /// <returns>Восстановление прежнего языка.</returns>
    private static RestoreLocale UseLocale(Locale locale)
    {
        var previous = Loc.Current;

        var localization = new CoreLocalization(
            new InMemoryLocaleStore(locale),
            initialLocale: locale);

        localization.Initialize();
        Loc.Current = localization;

        return new RestoreLocale(previous);
    }

    /// <summary>
    /// Возвращает прежний модульный перевод после теста.
    /// </summary>
    /// <param name="previous">Сервис перевода, который был до теста.</param>
    private sealed class RestoreLocale(ILocalization previous) : IDisposable
    {
        public void Dispose() => Loc.Current = previous;
    }
}
