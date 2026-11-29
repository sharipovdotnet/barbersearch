using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Ближайший старт после смены услуги: та же семантика, что у веб-функции
/// <c>findNearestSlot</c> (<c>frontend/src/lib/barber-slots.ts</c>).
/// </summary>
/// <remarks>
/// Сравниваются абсолютные инстанты, а не строки, поэтому один и тот же момент с разными
/// смещениями считается совпадением. Битый ISO не роняет подсказку: возвращается первый слот.
/// </remarks>
public sealed class BarberSlotNearestTests
{
    private static readonly DateOnly Day = new(2026, 11, 15);

    [Fact]
    public void Find_ExactMatch_ReturnsThatSlot()
    {
        var slots = Slots(10, 0, 11, 0);

        var found = BarberSlotNearest.Find(slots, At(11, 0));

        Assert.Same(slots[1], found);
    }

    [Fact]
    public void Find_TargetBetweenSlots_ReturnsNearestFuture()
    {
        var slots = Slots(10, 0, 10, 30, 11, 0);

        var found = BarberSlotNearest.Find(slots, At(10, 10));

        Assert.Same(slots[1], found);
    }

    [Fact]
    public void Find_AllStartsBeforeTarget_ReturnsLastSlot()
    {
        var slots = Slots(10, 0, 10, 30, 11, 0);

        var found = BarberSlotNearest.Find(slots, At(12, 0));

        Assert.Same(slots[2], found);
    }

    [Fact]
    public void Find_EmptyList_ReturnsNull()
    {
        Assert.Null(BarberSlotNearest.Find([], At(10, 0)));
        Assert.Null(BarberSlotNearest.Find([], "2026-11-15T10:00:00+03:00"));
    }

    [Fact]
    public void Find_BrokenIso_ReturnsFirstSlot()
    {
        var slots = Slots(10, 0, 10, 30);

        var found = BarberSlotNearest.Find(slots, "не дата");

        Assert.Same(slots[0], found);
    }

    [Fact]
    public void Find_NullIso_ReturnsFirstSlot()
    {
        var slots = Slots(10, 0, 10, 30);

        Assert.Same(slots[0], BarberSlotNearest.Find(slots, null));
    }

    [Fact]
    public void Find_IsoWithAnotherOffset_ComparesAbsoluteInstants()
    {
        var slots = Slots(10, 0, 10, 30);
        var target = new DateTimeOffset(2026, 11, 15, 7, 30, 0, TimeSpan.Zero);

        var found = BarberSlotNearest.Find(slots, "2026-11-15T07:30:00Z");

        Assert.Same(slots[1], found);
        Assert.Equal(target, found!.StartAt);
    }

    private static DateTimeOffset At(int hour, int minute) =>
        new(Day.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(3));

    private static BarberSlotOption[] Slots(params int[] hourMinutePairs)
    {
        var slots = new BarberSlotOption[hourMinutePairs.Length / 2];

        for (var index = 0; index < slots.Length; index++)
        {
            var start = At(hourMinutePairs[index * 2], hourMinutePairs[(index * 2) + 1]);

            slots[index] = new BarberSlotOption(start, start.AddMinutes(30), "10:00–10:30");
        }

        return slots;
    }
}
