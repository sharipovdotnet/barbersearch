namespace BarberSearch.Mobile.Controls;

/// <summary>
/// Статистика: lucide <c>chart-no-axes-column</c> из веба — три вертикальные полосы.
/// </summary>
/// <remarks>
/// <para>
/// Знак собран геометрией, а не картинкой, по той же причине, что
/// <see cref="BellMark"/> и <see cref="ScissorsMark"/>: цвет контура приходит из темы
/// через <see cref="StrokeColor"/>, а растрированный SVG застыл бы на одном цвете.
/// </para>
/// <para>
/// В кабинете знак стоит в шапке слева от колокольчика и открывает статистику мастера:
/// кабинет остаётся экраном с четырьмя разделами, а статистика — страницей поверх него.
/// </para>
/// </remarks>
public partial class ChartMark : ContentView
{
    /// <summary>
    /// Биндинг-свойство <see cref="StrokeColor"/>.
    /// </summary>
    public static readonly BindableProperty StrokeColorProperty =
        BindableProperty.Create(
            nameof(StrokeColor),
            typeof(Color),
            typeof(ChartMark),
            propertyChanged: OnStrokeColorChanged);

    /// <summary>
    /// Создаёт знак статистики.
    /// </summary>
    public ChartMark() => InitializeComponent();

    /// <summary>
    /// Цвет контура; <c>null</c> — знак не рисуется.
    /// </summary>
    public Color? StrokeColor
    {
        get => (Color?)GetValue(StrokeColorProperty);
        set => SetValue(StrokeColorProperty, value);
    }

    private static void OnStrokeColorChanged(
        BindableObject bindable,
        object oldValue,
        object newValue)
    {
        var mark = (ChartMark)bindable;
        var color = newValue as Color ?? Colors.Transparent;
        mark.Mark.Stroke = new SolidColorBrush(color);
    }
}
