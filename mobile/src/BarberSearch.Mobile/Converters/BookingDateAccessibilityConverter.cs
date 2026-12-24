using System.Globalization;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Converters;

/// <summary>
/// Подпись карточки даты для экранного диктора: «ЧТ, 15 нояб».
/// </summary>
/// <remarks>
/// Видимые части карточки — три отдельные подписи, а жест нажатия висит на рамке: диктору
/// нужна одна строка. Она собирается из уже готовых подписей Core, без повторного
/// форматирования даты, поэтому совпадает с тем, что человек видит на карточке.
/// </remarks>
public sealed class BookingDateAccessibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is BookingDateOption option
            ? $"{option.WeekdayText}, {option.DayText} {option.MonthText}"
            : string.Empty;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
