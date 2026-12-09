using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Search;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки переноса контекста записи из поиска в карточку мастера.
/// </summary>
/// <remarks>
/// Строка маршрута — единственный формат, который знает карточка, поэтому проверяются и
/// круговой рейс, и частичные значения, и мусор: битый параметр не должен ронять экран.
/// </remarks>
public sealed class BookingPrefillTests
{
    private static readonly Guid ServiceId = Guid.Parse("9e100000-0000-4000-8000-000000000004");

    [Fact]
    public void Encode_EmptyPrefill_ReturnsEmptyString() =>
        Assert.Equal(string.Empty, BookingPrefill.Empty.Encode());

    [Fact]
    public void Encode_FullPrefill_UsesDateHourMinuteAndServiceInInvariantForm() =>
        Assert.Equal(
            "2026-11-15~14:30~9e100000-0000-4000-8000-000000000004",
            new BookingPrefill
            {
                Date = new DateOnly(2026, 11, 15),
                Time = new TimeOnly(14, 30),
                ServiceId = ServiceId,
            }.Encode());

    [Fact]
    public void Decode_EncodedPrefill_RoundTripsEveryValue()
    {
        var original = new BookingPrefill
        {
            Date = new DateOnly(2026, 11, 15),
            Time = new TimeOnly(9, 5),
            ServiceId = ServiceId,
        };

        Assert.Equal(original, BookingPrefill.Decode(original.Encode()));
    }

    [Fact]
    public void Decode_UrlEncodedPrefill_IsReadTheSame()
    {
        var prefill = new BookingPrefill
        {
            Date = new DateOnly(2026, 11, 15),
            Time = new TimeOnly(14, 30),
            ServiceId = ServiceId,
        };

        var encoded = Uri.EscapeDataString(prefill.Encode());

        Assert.Equal(prefill, BookingPrefill.Decode(encoded));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Decode_NoValue_ReturnsEmpty(string? value) =>
        Assert.Equal(BookingPrefill.Empty, BookingPrefill.Decode(value));

    [Fact]
    public void Decode_DateOnly_KeepsDateAndLeavesTimeAndServiceEmpty()
    {
        var prefill = BookingPrefill.Decode("2026-11-15");

        Assert.Equal(new DateOnly(2026, 11, 15), prefill.Date);
        Assert.Null(prefill.Time);
        Assert.Null(prefill.ServiceId);
    }

    [Fact]
    public void Decode_PartialPrefill_KeepsOnlyPresentValues()
    {
        var prefill = BookingPrefill.Decode("2026-11-15~~9e100000-0000-4000-8000-000000000004");

        Assert.Equal(new DateOnly(2026, 11, 15), prefill.Date);
        Assert.Null(prefill.Time);
        Assert.Equal(ServiceId, prefill.ServiceId);
    }

    [Fact]
    public void Decode_TimeWithoutDate_KeepsTime()
    {
        var prefill = BookingPrefill.Decode("~14:30~");

        Assert.Null(prefill.Date);
        Assert.Equal(new TimeOnly(14, 30), prefill.Time);
    }

    [Theory]
    [InlineData("2026-02-30~14:30~")]
    [InlineData("not-a-date~14:30~")]
    public void Decode_InvalidDate_DropsDateAndKeepsValidTime(string value)
    {
        var prefill = BookingPrefill.Decode(value);

        Assert.Null(prefill.Date);
        Assert.Equal(new TimeOnly(14, 30), prefill.Time);
    }

    [Theory]
    [InlineData("2026-11-15~25:00~")]
    [InlineData("2026-11-15~2:30 PM~")]
    public void Decode_InvalidTime_DropsTimeAndKeepsValidDate(string value)
    {
        var prefill = BookingPrefill.Decode(value);

        Assert.Equal(new DateOnly(2026, 11, 15), prefill.Date);
        Assert.Null(prefill.Time);
    }

    [Fact]
    public void Decode_InvalidDateAndTime_DropsBoth()
    {
        var prefill = BookingPrefill.Decode("2026-02-30~25:00~");

        Assert.Null(prefill.Date);
        Assert.Null(prefill.Time);
    }

    [Fact]
    public void Decode_UnknownService_KeepsTheIdForTheCardsOwnGuard()
    {
        var unknown = Guid.Parse("9e100000-0000-4000-8000-00000000ffff");

        var prefill = BookingPrefill.Decode($"2026-11-15~14:30~{unknown:D}");

        Assert.Equal(unknown, prefill.ServiceId);
    }

    [Fact]
    public void Decode_InvalidService_DropsTheId()
    {
        var prefill = BookingPrefill.Decode("2026-11-15~14:30~not-a-guid");

        Assert.Equal(new DateOnly(2026, 11, 15), prefill.Date);
        Assert.Equal(new TimeOnly(14, 30), prefill.Time);
        Assert.Null(prefill.ServiceId);
    }

    [Fact]
    public void FromFilters_CarriesOnlyDateHourMinuteAndService()
    {
        var filters = new BarberSearchFilters
        {
            City = "Тюмень",
            Date = new DateOnly(2026, 11, 15),
            Time = new TimeOnly(14, 30),
            SpecializationId = Guid.NewGuid(),
            HairServiceId = ServiceId,
            AdditionalService = "борода",
            SalonType = SalonType.Barbershop,
            Latitude = 56.8389,
            Longitude = 60.6057,
        };

        var prefill = BookingPrefill.FromFilters(filters);

        Assert.Equal(new DateOnly(2026, 11, 15), prefill.Date);
        Assert.Equal(new TimeOnly(14, 30), prefill.Time);
        Assert.Equal(ServiceId, prefill.ServiceId);

        // В маршруте ровно три части: ни города, ни специализации, ни типа заведения.
        Assert.Equal(3, prefill.Encode().Split('~').Length);
    }

    [Fact]
    public void FromFilters_NoSearch_ReturnsEmpty() =>
        Assert.True(BookingPrefill.FromFilters(null).IsEmpty);

    [Fact]
    public void IsEmpty_TimeOnly_IsNotEmpty() =>
        Assert.False(new BookingPrefill { Time = new TimeOnly(14, 30) }.IsEmpty);

    [Theory]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    public void ResolveDate_WithinHorizon_KeepsCarriedDay(int day)
    {
        var prefill = new BookingPrefill { Date = new DateOnly(2026, 11, day) };

        Assert.Equal(new DateOnly(2026, 11, day), prefill.ResolveDate(new DateOnly(2026, 11, 15), 30));
    }

    [Fact]
    public void ResolveDate_PastDay_ReturnsSalonToday()
    {
        var prefill = new BookingPrefill { Date = new DateOnly(2026, 11, 14) };

        Assert.Equal(new DateOnly(2026, 11, 15), prefill.ResolveDate(new DateOnly(2026, 11, 15), 30));
    }

    [Fact]
    public void ResolveDate_DayBeyondHorizon_ReturnsSalonToday()
    {
        var prefill = new BookingPrefill { Date = new DateOnly(2026, 12, 16) };

        Assert.Equal(new DateOnly(2026, 11, 15), prefill.ResolveDate(new DateOnly(2026, 11, 15), 30));
    }

    [Fact]
    public void ResolveDate_NoCarriedDay_ReturnsSalonToday()
    {
        var prefill = new BookingPrefill { Time = new TimeOnly(14, 30) };

        Assert.Equal(new DateOnly(2026, 11, 15), prefill.ResolveDate(new DateOnly(2026, 11, 15), 30));
    }
}
