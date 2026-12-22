namespace BarberSearch.Mobile.Controls;

/// <summary>
/// Плашка «данные из кэша» над содержимым экрана.
/// </summary>
/// <remarks>
/// <para>
/// Текст приходит готовой строкой <c>OfflineText.Notice</c>: контрол не знает ни про кэш, ни
/// про язык, поэтому один элемент служит всем экранам и не тащит собственных строк интерфейса.
/// Свойство <see cref="Text"/> — единственное входное: страница привязывает к нему
/// <c>OfflineNotice</c>, а видимость — к <c>HasOfflineNotice</c>.
/// </para>
/// <para>
/// Элемент прозрачен для нажатий: пометка не перекрывает кнопки и жесты содержимого под ней.
/// </para>
/// </remarks>
public partial class OfflineNoticeView : ContentView
{
    /// <summary>
    /// Биндинг-свойство <see cref="Text"/>.
    /// </summary>
    public static readonly BindableProperty TextProperty = BindableProperty.Create(
        nameof(Text),
        typeof(string),
        typeof(OfflineNoticeView),
        string.Empty,
        propertyChanged: OnTextChanged);

    /// <summary>
    /// Создаёт плашку.
    /// </summary>
    public OfflineNoticeView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Текст пометки; пустая строка, пока данные свежие.
    /// </summary>
    public string Text
    {
        get => (string?)GetValue(TextProperty) ?? string.Empty;
        set => SetValue(TextProperty, value);
    }

    private static void OnTextChanged(
        BindableObject bindable,
        object oldValue,
        object newValue) =>
        ((OfflineNoticeView)bindable).NoticeLabel.Text = newValue as string ?? string.Empty;
}
