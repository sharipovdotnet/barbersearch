using Microsoft.Maui.Controls.Shapes;

namespace BarberSearch.Mobile.Controls;

/// <summary>
/// Строка меню «Ещё» кабинета мастера: lucide-контур, подпись и цель нажатия на всю
/// полосу строки.
/// </summary>
/// <remarks>
/// <para>
/// Строка повторяет приём <see cref="CabinetTab"/>: прозрачная нативная <c>Button</c> на
/// всю ячейку — единственный узел дерева доступности, а контур и подпись поверх неё
/// прозрачны для ввода и исключены из дерева доступности вместе с потомками, поэтому
/// диктор не читает подпись дважды. Высота 48 pt — цель под палец с запасом к минимуму
/// 44 pt (AGENT.md §8.3).
/// </para>
/// <para>
/// Контур приходит строкой SVG-пути из <see cref="CabinetIcons"/> и рисуется тем же
/// <c>Path</c>, что у вкладок: цвет задают кисти из существующих токенов, поэтому смена
/// темы перекрашивает строку на месте. Цвет — <c>MutedForeground</c>: пункт меню не
/// выбранная вкладка, а действие списка.
/// </para>
/// </remarks>
public partial class CabinetMenuRow : ContentView
{
    private static readonly PathGeometryConverter IconConverter = new();

    /// <summary>
    /// Биндинг-свойство <see cref="Title"/>.
    /// </summary>
    public static readonly BindableProperty TitleProperty = BindableProperty.Create(
        nameof(Title),
        typeof(string),
        typeof(CabinetMenuRow),
        string.Empty,
        propertyChanged: OnTitleChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="IconData"/>.
    /// </summary>
    public static readonly BindableProperty IconDataProperty = BindableProperty.Create(
        nameof(IconData),
        typeof(string),
        typeof(CabinetMenuRow),
        string.Empty,
        propertyChanged: OnIconDataChanged);

    /// <summary>
    /// Создаёт строку меню с пустой подписью и без контура.
    /// </summary>
    public CabinetMenuRow() => InitializeComponent();

    /// <summary>
    /// Нажатие на строку; подпись уже локализована родителем.
    /// </summary>
    public event EventHandler? Clicked;

    /// <summary>
    /// Локализованная подпись строки; она же её описание для экранного диктора.
    /// </summary>
    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>
    /// SVG-путь контура на холсте 24×24.
    /// </summary>
    public string IconData
    {
        get => (string)GetValue(IconDataProperty);
        set => SetValue(IconDataProperty, value);
    }

    private static void OnTitleChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var row = (CabinetMenuRow)bindable;
        var title = newValue as string ?? string.Empty;

        row.TitleLabel.Text = title;

        if (!string.IsNullOrEmpty(title))
        {
            SemanticProperties.SetDescription(row.TapButton, title);
        }
    }

    private static void OnIconDataChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var row = (CabinetMenuRow)bindable;
        var data = newValue as string;

        row.Icon.Data = string.IsNullOrWhiteSpace(data)
            ? null
            : IconConverter.ConvertFromInvariantString(data) as Geometry;
    }

    private void OnRowClicked(object? sender, EventArgs e) =>
        Clicked?.Invoke(this, EventArgs.Empty);
}
