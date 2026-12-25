namespace BarberSearch.Mobile.Controls;

/// <summary>
/// Выход в «Мой кабинет»: lucide <c>house</c> — контур домика.
/// </summary>
/// <remarks>
/// <para>
/// Знак собран геометрией, а не картинкой, по той же причине, что
/// <see cref="ChartMark"/> и <see cref="BellMark"/>: цвет контура приходит из темы
/// через <see cref="StrokeColor"/>, а растрированный SVG застыл бы на одном цвете.
/// </para>
/// <para>
/// В шапке кабинета знак стоит слева от подписи в пилюле «Мой кабинет»: она заменяет
/// стрелку «назад» скрытой панели навигации Shell и возвращает в корень «Профиля».
/// </para>
/// </remarks>
public partial class HomeMark : ContentView
{
    /// <summary>
    /// Биндинг-свойство <see cref="StrokeColor"/>.
    /// </summary>
    public static readonly BindableProperty StrokeColorProperty =
        BindableProperty.Create(
            nameof(StrokeColor),
            typeof(Color),
            typeof(HomeMark),
            propertyChanged: OnStrokeColorChanged);

    /// <summary>
    /// Создаёт знак «Мой кабинет».
    /// </summary>
    public HomeMark() => InitializeComponent();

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
        var mark = (HomeMark)bindable;
        var color = newValue as Color ?? Colors.Transparent;
        mark.Mark.Stroke = new SolidColorBrush(color);
    }
}
