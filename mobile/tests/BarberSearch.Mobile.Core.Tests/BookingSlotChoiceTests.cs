using BarberSearch.Mobile.Core.Search;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки автовыбора слота по времени из поиска.
/// </summary>
/// <remarks>
/// Слоты — UTC-инстанты, а перенесённое время — часы салона, поэтому все ожидания заданы через
/// московский пояс (+3): без перевода правило сравнивало бы разные величины.
/// </remarks>
public sealed class BookingSlotChoiceTests
{
    private static readonly TimeZoneInfo Moscow = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow");
    private static readonly DateOnly Date = new(2026, 11, 15);

    [Fact]
    public void Find_ExactTime_ReturnsThatSlot()
    {
        var exact = Slot(11, 30);
        var slots = new[] { Slot(7, 0), exact, Slot(13, 0) };

        Assert.Same(exact, BookingSlotChoice.Find(slots, new TimeOnly(14, 30), Moscow));
    }

    [Fact]
    public void Find_NoExactTime_ReturnsFirstFreeSlotLater()
    {
        var later = Slot(13, 0);
        var slots = new[] { Slot(7, 0), Slot(11, 30), later };

        Assert.Same(later, BookingSlotChoice.Find(slots, new TimeOnly(14, 31), Moscow));
    }

    [Fact]
    public void Find_NoLaterSlot_ReturnsFirstFreeSlotOfDay()
    {
        var slots = new[] { Slot(7, 0), Slot(9, 0) };

        Assert.Same(slots[0], BookingSlotChoice.Find(slots, new TimeOnly(18, 0), Moscow));
    }

    [Fact]
    public void Find_EmptyGrid_ReturnsNull() =>
        Assert.Null(BookingSlotChoice.Find([], new TimeOnly(14, 30), Moscow));

    [Fact]
    public void Find_UnsortedGrid_ReturnsEarliestLaterSlot()
    {
        var earliestLater = Slot(11, 30);
        var slots = new[] { Slot(13, 0), earliestLater };

        Assert.Same(earliestLater, BookingSlotChoice.Find(slots, new TimeOnly(14, 0), Moscow));
    }

    [Fact]
    public void Find_ComparesTimeInSalonZone()
    {
        // 15:30 UTC — это 18:30 в Москве: точное совпадение в поясе салона, а не в UTC.
        var exactInSalon = Slot(15, 30);
        var slots = new[] { exactInSalon, Slot(16, 30) };

        Assert.Same(exactInSalon, BookingSlotChoice.Find(slots, new TimeOnly(18, 30), Moscow));
    }

    [Fact]
    public void Find_UnknownZone_FallsBackToUtc()
    {
        var exactInUtc = Slot(14, 30);

        Assert.Same(exactInUtc, BookingSlotChoice.Find([exactInUtc], new TimeOnly(14, 30), null));
    }

    /// <summary>
    /// Слот на заданное UTC-время: в московском поясе он показывается на три часа позже.
    /// </summary>
    private static BarberSlotOption Slot(int utcHour, int utcMinute)
    {
        var start = new DateTimeOffset(Date.ToDateTime(new TimeOnly(utcHour, utcMinute)), TimeSpan.Zero);

        return new BarberSlotOption(start, start.AddMinutes(45), "слот");
    }
}
