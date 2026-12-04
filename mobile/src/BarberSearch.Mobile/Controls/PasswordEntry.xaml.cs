using System.Windows.Input;
using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Controls;

/// <summary>
/// Поле пароля с кнопкой-глазом: показать и снова скрыть набранные символы.
/// </summary>
/// <remarks>
/// <para>
/// Контрол заменяет скрытое поле пароля на формах входа, регистрации, безопасности
/// и личных данных. Внутри — обычный <see cref="Entry"/> из глобального стиля
/// (<c>Resources/Styles/Styles.xaml</c>: прозрачный фон, 44 pt, Geist), поэтому высота и
/// типографика остаются общими; сверху в той же ячейке <see cref="Grid"/> лежит
/// <see cref="ImageButton"/> 44×44 у правого края. Правый нативный inset поля (44 dp) держит
/// текст, подсказку и курсор левее иконки, не укорачивая подчёркивание.
/// </para>
/// <para>
/// <see cref="Text"/>, <see cref="Placeholder"/> и <see cref="ReturnCommand"/> — те же
/// свойства, что нужны страницам; <see cref="Text"/> по умолчанию двусторонний, поэтому
/// привязка ViewModel работает как у <c>Entry</c>. <c>IsEnabled</c> не дублируется: MAUI
/// наследует его визуальным деревом, и неактивная форма гасит и поле, и кнопку.
/// </para>
/// <para>
/// Подписи кнопки приходят из <see cref="PasswordVisibilityText"/> и меняются при каждом
/// переключении: пока пароль скрыт, скринридер читает «Показать пароль», после нажатия —
/// «Скрыть пароль». Русский текст в контроле не хранится.
/// </para>
/// </remarks>
public partial class PasswordEntry : ContentView
{
    /// <summary>
    /// Биндинг-свойство <see cref="Text"/>.
    /// </summary>
    public static readonly BindableProperty TextProperty =
        BindableProperty.Create(
            nameof(Text),
            typeof(string),
            typeof(PasswordEntry),
            string.Empty,
            defaultBindingMode: BindingMode.TwoWay,
            propertyChanged: OnTextChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="Placeholder"/>.
    /// </summary>
    public static readonly BindableProperty PlaceholderProperty =
        BindableProperty.Create(
            nameof(Placeholder),
            typeof(string),
            typeof(PasswordEntry),
            string.Empty,
            propertyChanged: OnPlaceholderChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="ReturnCommand"/>.
    /// </summary>
    public static readonly BindableProperty ReturnCommandProperty =
        BindableProperty.Create(
            nameof(ReturnCommand),
            typeof(ICommand),
            typeof(PasswordEntry),
            propertyChanged: OnReturnCommandChanged);

    /// <summary>
    /// Защита от эха: присваивание текста полю не должно возвращаться в <see cref="Text"/>.
    /// </summary>
    private bool _isSyncingText;

    /// <summary>
    /// Создаёт поле с иконкой глаза.
    /// </summary>
    public PasswordEntry()
    {
        InitializeComponent();

        PasswordField.HandlerChanged += OnEntryHandlerChanged;
        PasswordField.Loaded += OnEntryLoaded;
        UpdateToggleState();
    }

    /// <summary>
    /// Текст пароля; по умолчанию двусторонняя привязка.
    /// </summary>
    public string Text
    {
        get => (string?)GetValue(TextProperty) ?? string.Empty;
        set => SetValue(TextProperty, value);
    }

    /// <summary>
    /// Подсказка пустого поля.
    /// </summary>
    public string Placeholder
    {
        get => (string?)GetValue(PlaceholderProperty) ?? string.Empty;
        set => SetValue(PlaceholderProperty, value);
    }

    /// <summary>
    /// Команда клавиши возврата на клавиатуре, как у <see cref="Entry.ReturnCommand"/>.
    /// </summary>
    public ICommand? ReturnCommand
    {
        get => (ICommand?)GetValue(ReturnCommandProperty);
        set => SetValue(ReturnCommandProperty, value);
    }

    private static void OnTextChanged(
        BindableObject bindable,
        object oldValue,
        object newValue)
    {
        var control = (PasswordEntry)bindable;

        if (control._isSyncingText)
        {
            return;
        }

        control._isSyncingText = true;

        try
        {
            control.PasswordField.Text = newValue as string ?? string.Empty;
        }
        finally
        {
            control._isSyncingText = false;
        }
    }

    private static void OnPlaceholderChanged(
        BindableObject bindable,
        object oldValue,
        object newValue) =>
        ((PasswordEntry)bindable).PasswordField.Placeholder = newValue as string ?? string.Empty;

    private static void OnReturnCommandChanged(
        BindableObject bindable,
        object oldValue,
        object newValue) =>
        ((PasswordEntry)bindable).PasswordField.ReturnCommand = newValue as ICommand;

    /// <summary>
    /// Пересчитывает нативный inset, когда платформа создала или пересоздала вид поля.
    /// </summary>
    private void OnEntryHandlerChanged(object? sender, EventArgs e) => ApplyContentInsets();

    /// <summary>
    /// Повторяет inset после раскладки: к этому моменту платформа уже выставила свои отступы.
    /// </summary>
    private void OnEntryLoaded(object? sender, EventArgs e) => ApplyContentInsets();

    /// <summary>
    /// Задаёт нативный правый отступ под кнопку-глаз, не трогая ширину поля.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Именно padding, а не <c>Margin</c>: <c>Margin</c> сужает сам <see cref="Entry"/> вместе
    /// с нативным подчёркиванием, и линия поля становится короче, чем у соседних полей. Inset
    /// сдвигает только текст, подсказку и каретку, а линия остаётся во всю ширину.
    /// </para>
    /// <para>
    /// Вызывается и на <c>HandlerChanged</c>, и на <c>Loaded</c>: при пересоздании handler'а
    /// (например, после смены конфигурации) новый нативный вид приходит с заводскими
    /// отступами. Правый отступ задаётся целиком, а не прибавляется, поэтому повторный вызов
    /// ничего не накапливает; остальные отступы сохраняются как есть.
    /// </para>
    /// <para>
    /// iOS не имеет прямого padding у <c>UITextField</c>, поэтому 44 pt справа резервирует
    /// прозрачный <c>RightView</c> — тот же эффект для текста и каретки.
    /// </para>
    /// </remarks>
    private void ApplyContentInsets()
    {
#if ANDROID
        if (PasswordField.Handler?.PlatformView is Android.Widget.EditText field)
        {
            var density = field.Context?.Resources?.DisplayMetrics?.Density ?? 1f;
            var inset = (int)Math.Round(44 * density);

            field.SetPadding(
                field.PaddingLeft,
                field.PaddingTop,
                inset,
                field.PaddingBottom);
        }
#elif IOS
        if (PasswordField.Handler?.PlatformView is UIKit.UITextField field)
        {
            field.RightView = new UIKit.UIView(new CoreGraphics.CGRect(0, 0, 44, 44))
            {
                UserInteractionEnabled = false,
                BackgroundColor = UIKit.UIColor.Clear,
            };
            field.RightViewMode = UIKit.UITextFieldViewMode.Always;
        }
#endif
    }

    /// <summary>
    /// Передаёт набранный текст в <see cref="Text"/> и не зацикливается на эхе.
    /// </summary>
    private void OnPasswordTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_isSyncingText)
        {
            return;
        }

        _isSyncingText = true;

        try
        {
            Text = e.NewTextValue ?? string.Empty;
        }
        finally
        {
            _isSyncingText = false;
        }
    }

    /// <summary>
    /// Показывает или скрывает пароль и оставляет фокус в поле.
    /// </summary>
    /// <remarks>
    /// Фокус возвращается намеренно: на Android смена <c>IsPassword</c> меняет тип ввода,
    /// и без явного <c>Focus()</c> клавиатура может закрыться посреди набора.
    /// Позиция курсора сохраняется, чтобы человек продолжил печатать там же, где остановился.
    /// </remarks>
    private void OnToggleClicked(object? sender, EventArgs e)
    {
        var caret = PasswordField.CursorPosition;

        PasswordField.IsPassword = !PasswordField.IsPassword;
        UpdateToggleState();

        if (caret >= 0)
        {
            PasswordField.CursorPosition = Math.Min(
                caret,
                PasswordField.Text?.Length ?? 0);
        }

        PasswordField.Focus();

        // Второй вызов — на следующем кадре: смена типа ввода применяется асинхронно,
        // и немедленный Focus может прийти до неё.
        Dispatcher.Dispatch(() => PasswordField.Focus());
    }

    /// <summary>
    /// Переключает видимую кнопку и её подпись для скринридера.
    /// </summary>
    private void UpdateToggleState()
    {
        var isPasswordVisible = !PasswordField.IsPassword;

        ShowButton.IsVisible = !isPasswordVisible;
        HideButton.IsVisible = isPasswordVisible;

        SemanticProperties.SetDescription(ShowButton, PasswordVisibilityText.Show);
        SemanticProperties.SetDescription(HideButton, PasswordVisibilityText.Hide);
    }
}
