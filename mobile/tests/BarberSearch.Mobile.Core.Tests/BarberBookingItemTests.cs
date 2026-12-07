using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки строки списка записей кабинета: каким статусам и видам строк доступна правка цены.
/// </summary>
/// <remarks>
/// Кнопка «Цена» в XAML видна по <see cref="BarberBookingItem.CanChangePrice"/>, поэтому
/// регрессия здесь молча вернула бы её в историю. Тесты фиксируют главное: правило зависит
/// от статуса записи, а не от списка, в котором строка оказалась.
/// </remarks>
public sealed class BarberBookingItemTests
{
    [Theory]
    [InlineData(BookingStatus.Pending, true, true)]
    [InlineData(BookingStatus.Confirmed, true, true)]
    [InlineData(BookingStatus.Completed, false, false)]
    [InlineData(BookingStatus.Cancelled, false, false)]
    [InlineData(BookingStatus.NoShow, false, false)]
    public void CanChangePrice_ByStatus_AllowsOnlyActiveVisit(
        BookingStatus status,
        bool isUpcoming,
        bool expected)
    {
        var booking = BarberCabinetFixtures.Booking(status: status);
        var item = BarberCabinetFixtures.Item(booking, isUpcoming);

        Assert.Equal(expected, item.CanChangePrice);
    }

    /// <summary>
    /// Строка-окно вне цены: у неё нет визита, и кнопка «Цена» не должна появляться.
    /// </summary>
    [Fact]
    public void CanChangePrice_GapWindow_IsFalse()
    {
        var gap = BarberBookingItem.Gap(
            BarberCabinetFixtures.Now,
            BarberCabinetFixtures.Now.AddMinutes(30),
            30,
            TimeZoneInfo.Utc);

        Assert.True(gap.IsGap);
        Assert.False(gap.CanChangePrice);
    }

    /// <summary>
    /// Завершённая запись остаётся без правки цены, даже если строка ошибочно попала
    /// в «Ближайшие»: правило смотрит на статус, а не на принадлежность списку.
    /// </summary>
    [Fact]
    public void CanChangePrice_CompletedMarkedUpcoming_IsFalse()
    {
        var booking = BarberCabinetFixtures.Booking(status: BookingStatus.Completed);
        var item = BarberCabinetFixtures.Item(booking, isUpcoming: true);

        Assert.True(item.IsUpcoming);
        Assert.False(item.CanChangePrice);
    }
}
