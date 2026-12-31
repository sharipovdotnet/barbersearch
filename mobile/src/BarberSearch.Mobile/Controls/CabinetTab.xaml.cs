using BarberSearch.Mobile.Core.Localization;
using Microsoft.Maui.Controls.Shapes;

namespace BarberSearch.Mobile.Controls;

/// <summary>
/// Вкладка нижней панели кабинета мастера: lucide-контур (у «Ещё» — три точки),
/// подпись и мягкая плашка выбранного состояния.
/// </summary>
/// <remarks>
/// <para>
/// Контур приходит строкой SVG-пути из <see cref="CabinetIcons"/> — это те же lucide, что в
/// навигации кабинета на вебе (плюс <c>chart-no-axes-column</c> для вкладки «Статистика»).
/// У «Ещё» контура нет: её знак — вариант <see cref="IsEllipsis"/>, три отдельных
/// <c>Ellipse</c> на том же холсте 24×24. Path из трёх нулевых подпутей имеет вырожденные
/// границы и при <c>Aspect="Uniform"</c> схлопывается в одну точку, а у Ellipse границы
/// обычные. Цвет, начертание и плашка выбранного состояния заданы визуальными
/// состояниями <c>Selected</c>/<c>Unselected</c> в XAML через AppThemeBinding, поэтому
/// вкладка перекрашивается и при смене темы, и при выборе; код только переключает
/// состояние и вариант знака.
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
    /// Биндинг-свойство <see cref="IsEllipsis"/>.
    /// </summary>
    public static readonly BindableProperty IsEllipsisProperty = BindableProperty.Create(
        nameof(IsEllipsis),
        typeof(bool),
        typeof(CabinetTab),
        false,
        propertyChanged: OnIsEllipsisChanged);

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
    /// Биндинг-свойство <see cref="BadgeText"/>.
    /// </summary>
    public static readonly BindableProperty BadgeTextProperty = BindableProperty.Create(
        nameof(BadgeText),
        typeof(string),
        typeof(CabinetTab),
        string.Empty,
        propertyChanged: OnBadgeTextChanged);

    /// <summary>
    /// Создаёт вкладку в невыбранном состоянии.
    /// </summary>
    public CabinetTab()
    {
        InitializeComponent();

        UpdateIconVariant();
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
    /// Рисовать ли знак «Ещё» тремя горизонтальными точками вместо SVG-контура
    /// <see cref="IconData"/>. Включает только вкладка «Ещё»; у остальных вкладок знак —
    /// контур по умолчанию.
    /// </summary>
    public bool IsEllipsis
    {
        get => (bool)GetValue(IsEllipsisProperty);
        set => SetValue(IsEllipsisProperty, value);
    }

    /// <summary>
    /// Выбрана ли вкладка; меняет визуальное состояние, а не цвета из кода.
    /// </summary>
    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    /// <summary>
    /// Подпись бейджа непрочитанных; пустая строка скрывает бейдж.
    /// </summary>
    /// <remarks>
    /// Это тот же текст, что у бейджа вкладки «Сообщения» клиента: «99+» для больших
    /// чисел, цифры до 99 и пустая строка при нуле. Видимостью плашки и описанием
    /// вкладки для диктора управляет это свойство, а не разметка страницы.
    /// </remarks>
    public string BadgeText
    {
        get => (string)GetValue(BadgeTextProperty);
        set => SetValue(BadgeTextProperty, value);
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

    private static void OnIsEllipsisChanged(BindableObject bindable, object oldValue, object newValue) =>
        ((CabinetTab)bindable).UpdateIconVariant();

    private static void OnIsSelectedChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var tab = (CabinetTab)bindable;

        tab.UpdateVisualState();
        tab.UpdateSemanticDescription();
    }

    private static void OnBadgeTextChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var tab = (CabinetTab)bindable;
        var badge = newValue as string ?? string.Empty;

        tab.BadgeLabel.Text = badge;
        tab.Badge.IsVisible = badge.Length > 0;
        tab.UpdateSemanticDescription();
    }

    /// <summary>
    /// Описание единственной кликабельной цели вкладки: подпись и пометка выбранного
    /// состояния, как у сегментов фильтра админки. С бейджем к подписи добавляется число
    /// непрочитанных: сам бейдж исключён из дерева доступности вместе с визуальным слоем.
    /// </summary>
    private void UpdateSemanticDescription()
    {
        var title = Title;

        if (string.IsNullOrEmpty(title))
        {
            return;
        }

        var description = string.IsNullOrEmpty(BadgeText)
            ? title
            : Loc.T("{0}, непрочитанных: {1}", title, BadgeText);

        SemanticProperties.SetDescription(
            TapButton,
            IsSelected ? Loc.T("{0}, выбрано", description) : description);
    }

    private void UpdateVisualState() =>
        VisualStateManager.GoToState(Cell, IsSelected ? "Selected" : "Unselected");

    /// <summary>
    /// Показывает один вариант знака: либо SVG-контур, либо три точки «Ещё».
    /// </summary>
    private void UpdateIconVariant()
    {
        Icon.IsVisible = !IsEllipsis;
        EllipsisDots.IsVisible = IsEllipsis;
    }

    private void OnCellClicked(object? sender, EventArgs e) =>
        Clicked?.Invoke(this, EventArgs.Empty);
}
