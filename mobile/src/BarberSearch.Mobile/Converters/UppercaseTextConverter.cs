using System.Globalization;
using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Converters;

/// <summary>
/// Поднимает подпись в верхний регистр на языке интерфейса.
/// </summary>
/// <remarks>
/// Ядро отдаёт русский месяц строчными («нояб»), а английский уже заглавными («NOV»).
/// Карточка даты показывает месяц заглавными в обоих языках, как на макете: конвертер
/// приводит подписи к одному виду, не меняя сами подписи в Core.
/// </remarks>
public sealed class UppercaseTextConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text ? text.ToUpper(Loc.Culture) : string.Empty;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
