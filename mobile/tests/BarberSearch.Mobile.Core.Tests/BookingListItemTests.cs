using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки телефона мастера в строке «Записей»: номер приходит в самой брони, а ссылка
/// <c>tel:</c> собирается только из цифр и знака «+», как в кабинете мастера.
/// </summary>
/// <remarks>
/// Кнопка звонка показывается только когда из номера получается непустая ссылка: строка без
/// цифр (например, один «+») не должна оставлять мёртвую кнопку. Строка неизменяема, поэтому
/// телефон читается из <see cref="BookingResponse"/> без наблюдаемых полей.
/// </remarks>
public sealed class BookingListItemTests
{
    private static readonly Guid BookingId = Guid.Parse("9e200000-0000-4000-8000-000000000001");

    private static readonly Guid UserId = Guid.Parse("9e200000-0000-4000-8000-000000000002");

    private static readonly Guid BarberProfileId = Guid.Parse("9e200000-0000-4000-8000-000000000003");

    private static readonly Guid BarberServiceId = Guid.Parse("9e200000-0000-4000-8000-000000000004");

    private static readonly Guid SalonId = Guid.Parse("9e200000-0000-4000-8000-000000000005");

    [Fact]
    public void Phone_CanonicalNumber_EnablesCall()
    {
        var item = Create("+79991234567");

        Assert.Equal("+79991234567", item.BarberPhoneNumber);
        Assert.True(item.HasBarberPhone);
        Assert.Equal("tel:+79991234567", item.BarberPhoneUri);
    }

    [Fact]
    public void Phone_FormattedNumber_NormalizesUri()
    {
        var item = Create("+7 (999) 123-45-67");

        Assert.Equal("tel:+79991234567", item.BarberPhoneUri);
        Assert.True(item.HasBarberPhone);
    }

    [Fact]
    public void Phone_MissingNumber_HidesCall()
    {
        var item = Create(null);

        Assert.Null(item.BarberPhoneNumber);
        Assert.False(item.HasBarberPhone);
        Assert.Equal(string.Empty, item.BarberPhoneUri);
    }

    [Fact]
    public void Phone_BlankNumber_HidesCall()
    {
        var item = Create("   ");

        Assert.Null(item.BarberPhoneNumber);
        Assert.False(item.HasBarberPhone);
        Assert.Equal(string.Empty, item.BarberPhoneUri);
    }

    [Fact]
    public void Phone_NoDigits_HidesCall()
    {
        var item = Create("+");

        Assert.Equal(string.Empty, item.BarberPhoneUri);
        Assert.False(item.HasBarberPhone);
    }

    [Fact]
    public void UpdatedAt_DefaultSnapshot_MapsToNull()
    {
        var item = Create("+79991234567");

        Assert.Null(item.UpdatedAt);
    }

    [Fact]
    public void UpdatedAt_ServerSnapshot_MapsToValue()
    {
        var updatedAt = new DateTimeOffset(2026, 11, 12, 8, 30, 0, TimeSpan.Zero);
        var item = new BookingListItem(
            Booking("+79991234567", updatedAt),
            new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(updatedAt, item.UpdatedAt);
    }

    private static BookingListItem Create(string? barberPhoneNumber) =>
        new(Booking(barberPhoneNumber), new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero));

    private static BookingResponse Booking(
        string? barberPhoneNumber,
        DateTimeOffset updatedAt = default) =>
        new(
            BookingId,
            UserId,
            BarberProfileId,
            BarberServiceId,
            SalonId,
            new DateTimeOffset(2026, 11, 20, 15, 30, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 20, 16, 15, 0, TimeSpan.Zero),
            2400m,
            BookingStatus.Confirmed,
            "idempotency-key",
            null,
            null,
            null,
            new DateTimeOffset(2026, 11, 10, 9, 0, 0, TimeSpan.Zero),
            false,
            barberPhoneNumber,
            updatedAt);
}
