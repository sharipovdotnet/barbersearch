using BarberSearch.Application.Notifications;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Общее окно напоминания: <c>(now, now + lead]</c>, «бронь создана внутри окна» и допуск
/// на опоздание тика — два интервала, но не больше пяти минут.
/// </summary>
public class ReminderWindowTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(60, 60, 120)]
    [InlineData(60, 1, 2)]
    [InlineData(60, 1800, 300)]
    [InlineData(60, 3600, 300)]
    [InlineData(0, 0, 120)]
    [InlineData(-5, -5, 120)]
    public void For_ComputesLeadAndClampedTolerance(
        int leadMinutes,
        int intervalSeconds,
        int expectedToleranceSeconds)
    {
        var window = ReminderWindow.For(leadMinutes, intervalSeconds);

        Assert.Equal(
            leadMinutes > 0 ? leadMinutes : ReminderWindow.DEFAULT_LEAD_MINUTES,
            window.LeadMinutes);
        Assert.Equal(
            TimeSpan.FromSeconds(expectedToleranceSeconds),
            window.LateTolerance);
    }

    [Fact]
    public void EndFor_IsNowPlusLead()
    {
        var window = ReminderWindow.For(60, 60);

        Assert.Equal(Now.AddMinutes(60), window.EndFor(Now));
    }

    [Fact]
    public void Contains_IsInclusiveAtTheEndAndExclusiveAtNow()
    {
        var window = ReminderWindow.For(60, 60);

        Assert.False(window.Contains(Now, Now));
        Assert.True(window.Contains(Now.AddSeconds(1), Now));
        Assert.True(window.Contains(Now.AddMinutes(60), Now));
        Assert.False(window.Contains(Now.AddMinutes(60).AddSeconds(1), Now));
    }

    [Fact]
    public void WasCreatedInsideWindow_IsTrueOnlyWhenCreatedAfterStartMinusLead()
    {
        var window = ReminderWindow.For(60, 60);
        var startAt = Now.AddMinutes(60);

        Assert.False(window.WasCreatedInsideWindow(startAt, Now));
        Assert.False(window.WasCreatedInsideWindow(startAt, Now.AddSeconds(-1)));
        Assert.True(window.WasCreatedInsideWindow(startAt, Now.AddSeconds(1)));
    }

    [Fact]
    public void IsLate_WithShortIntervalUsesTwoIntervals()
    {
        var window = ReminderWindow.For(60, 60);

        Assert.False(window.IsLate(Now.AddMinutes(58), Now));
        Assert.True(window.IsLate(Now.AddMinutes(58).AddSeconds(-1), Now));
        Assert.True(window.IsLate(Now.AddMinutes(55), Now));
    }

    [Fact]
    public void IsLate_WithLongIntervalUsesTheFiveMinuteCap()
    {
        var window = ReminderWindow.For(60, 3600);

        Assert.False(window.IsLate(Now.AddMinutes(55), Now));
        Assert.True(window.IsLate(Now.AddMinutes(55).AddSeconds(-1), Now));
    }
}
