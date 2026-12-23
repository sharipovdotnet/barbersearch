namespace BarberSearch.Mobile.Controls;

/// <summary>
/// Строка статуса операции outbox на экране-источнике.
/// </summary>
/// <remarks>
/// <para>
/// Текст приходит готовой строкой <c>OutboxText.Status</c> или <c>OutboxText.DescribeFailure</c>:
/// контрол не знает ни про очередь, ни про язык, поэтому один элемент служит всем экранам
/// и не тащит собственных строк интерфейса. Свойство <see cref="Text"/> — единственное
/// входное: страница привязывает к нему <c>PendingStatusText</c>, а видимость — к
/// <c>HasPendingOperation</c>. Статус <c>Conflict</c> тоже приходит строкой через
/// <c>OutboxText.Status</c> («Нужно решить»): контрол не хранит своих состояний и не
/// выбирает цвет по статусу.
/// </para>
/// <para>
/// Элемент прозрачен для нажатий: строка статуса не перекрывает кнопки и жесты содержимого,
/// в том числе «Повторить» и «Удалить» самой операции.
/// </para>
/// </remarks>
public partial class OutboxStatusView : ContentView
{
    /// <summary>
    /// Биндинг-свойство <see cref="Text"/>.
    /// </summary>
    public static readonly BindableProperty TextProperty = BindableProperty.Create(
        nameof(Text),
        typeof(string),
        typeof(OutboxStatusView),
        string.Empty,
        propertyChanged: OnTextChanged);

    /// <summary>
    /// Создаёт строку статуса.
    /// </summary>
    public OutboxStatusView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Текст статуса; пустая строка, пока операции нет.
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
        ((OutboxStatusView)bindable).StatusLabel.Text = newValue as string ?? string.Empty;
}
