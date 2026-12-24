using BarberSearch.Mobile.Core.Localization;
using Microsoft.Maui.Controls.Shapes;

namespace BarberSearch.Mobile.Controls;

/// <summary>
/// Вкладка нижней панели кабинета мастера: lucide-контур, подпись и мягкая плашка
/// выбранного состояния.
/// </summary>
/// <remarks>
/// <para>
/// Контур приходит строкой SVG-пути из <see cref="CabinetIcons"/> — это те же lucide
/// <c>calendar-check</c>, <c>calendar-clock</c>, <c>map-pin</c> и <c>user-round</c>, что в
/// навигации кабинета на вебе. Цвет, начертание и плашка выбранного состояния заданы
/// визуальными состояниями <c>Selected</c>/<c>Unselected</c> в XAML через AppThemeBinding,
/// поэтому вкладка перекрашивается и при смене темы, и при выборе; код только переключает
/// состояние.
/// </para>
/// <para>
/// Нажатие обрабатывает прозрачная нативная <c>Button</c> на всю ячейку: визуальный слой
/// прозрачен для ввода, а его потомки исключены из дерева доступности
/// (<c>ExcludedWithChildren</c>), поэтому диктор видит одну кликабельную цель. Описание
/// этой цели — подпись вкладки, у выбранной к ней добавляется «выбрано».
/// </para>
/// </remarks>
public partial class CabinetTab : ContentView
{
    private static readonly PathGeometryConverter IconConverter = new();

    /// <summary>
    /// Биндинг-свойство <see cref="Title"/>.
    /// </summary>
    public static readonly BindableProperty TitleProperty = BindableProperty.Create(
        nameof(Title),
        typeof(string),
        typeof(CabinetTab),
        string.Empty,
        propertyChanged: OnTitleChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="IconData"/>.
    /// </summary>
    public static readonly BindableProperty IconDataProperty = BindableProperty.Create(
        nameof(IconData),
        typeof(string),
        typeof(CabinetTab),
        string.Empty,
        propertyChanged: OnIconDataChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="IsSelected"/>.
    /// </summary>
    public static readonly BindableProperty IsSelectedProperty = BindableProperty.Create(
        nameof(IsSelected),
        typeof(bool),
        typeof(CabinetTab),
        false,
        propertyChanged: OnIsSelectedChanged);

    /// <summary>
    /// Создаёт вкладку в невыбранном состоянии.
    /// </summary>
    public CabinetTab()
    {
        InitializeComponent();

        UpdateVisualState();
    }

    /// <summary>
    /// Нажатие на вкладку: подпись уже локализована родителем.
    /// </summary>
    public event EventHandler? Clicked;

    /// <summary>
    /// Локализованная подпись вкладки; она же её описание для экранного диктора.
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

    /// <summary>
    /// Выбрана ли вкладка; меняет визуальное состояние, а не цвета из кода.
    /// </summary>
    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    private static void OnTitleChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var tab = (CabinetTab)bindable;
        var title = newValue as string ?? string.Empty;

        tab.TitleLabel.Text = title;
        tab.UpdateSemanticDescription();
    }

    private static void OnIconDataChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var tab = (CabinetTab)bindable;
        var data = newValue as string;

        tab.Icon.Data = string.IsNullOrWhiteSpace(data)
            ? null
            : IconConverter.ConvertFromInvariantString(data) as Geometry;
    }

    private static void OnIsSelectedChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var tab = (CabinetTab)bindable;

        tab.UpdateVisualState();
        tab.UpdateSemanticDescription();
    }

    /// <summary>
    /// Описание единственной кликабельной цели вкладки: подпись и пометка выбранного
    /// состояния, как у сегментов фильтра админки.
    /// </summary>
    private void UpdateSemanticDescription()
    {
        var title = Title;

        if (string.IsNullOrEmpty(title))
        {
            return;
        }

        SemanticProperties.SetDescription(
            TapButton,
            IsSelected ? Loc.T("{0}, выбрано", title) : title);
    }

    private void UpdateVisualState() =>
        VisualStateManager.GoToState(Cell, IsSelected ? "Selected" : "Unselected");

    private void OnCellClicked(object? sender, EventArgs e) =>
        Clicked?.Invoke(this, EventArgs.Empty);
}
