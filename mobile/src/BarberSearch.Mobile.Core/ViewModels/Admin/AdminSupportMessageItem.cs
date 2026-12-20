using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.ViewModels.Admin;

/// <summary>
/// Сообщение админской ленты поддержки: текст, подпись автора, время и автор.
/// </summary>
/// <remarks>
/// <para>
/// Повторяет подпись веб-пузыря (<c>frontend/src/components/admin/support-detail.tsx</c>):
/// у клиента — имя клиента, у оператора — имя администратора, удалённый администратор —
/// просто «Оператор». <see cref="IsCustomer"/> и <see cref="IsOperator"/> — флаги стороны
/// автора: сообщение клиента или оператора.
/// </para>
/// <para>
/// Время показывается в поясе, переданном экраном (обычно <see cref="TimeZoneInfo.Local"/>):
/// у обращения нет салона, поэтому это время устройства, эквивалент браузерного пояса веба.
/// Снимок автора хранится вместе со строкой, чтобы сверка ленты замечала смену автора и
/// пересобирала подпись.
/// </para>
/// </remarks>
public sealed class AdminSupportMessageItem
{
    private readonly bool _hasAuthor;
    private readonly Guid _authorId;
    private readonly string? _authorEmail;
    private readonly string? _authorFullName;

    /// <summary>
    /// Создаёт строку ленты из сообщения API.
    /// </summary>
    /// <param name="message">Сообщение из ответа сервера.</param>
    /// <param name="customerName">Имя клиента из <see cref="AdminSupportText.CustomerName"/>.</param>
    /// <param name="timeZone">Пояс показа; <c>null</c> — пояс устройства.</param>
    public AdminSupportMessageItem(
        AdminSupportMessageResponse message,
        string customerName,
        TimeZoneInfo? timeZone = null)
    {
        ArgumentNullException.ThrowIfNull(message);

        Id = message.Id;
        Body = message.Body;
        Sender = message.Sender;
        CreatedAt = message.CreatedAt;
        CustomerName = customerName;
        IsCustomer = message.Sender == SupportMessageSender.Customer;
        IsOperator = message.Sender == SupportMessageSender.Operator;
        AuthorLabel = AdminSupportText.MessageAuthorLabel(message, customerName);
        TimeText = SupportText.ShortDateTime(
            message.CreatedAt,
            timeZone ?? TimeZoneInfo.Local);

        var author = message.Author;

        _hasAuthor = author is not null;

        if (author is not null)
        {
            _authorId = author.Id;
            _authorEmail = author.Email;
            _authorFullName = author.FullName;
        }
    }

    /// <summary>
    /// Идентификатор сообщения: по нему дедуплицируется лента.
    /// </summary>
    public Guid Id { get; }

    /// <summary>
    /// Текст сообщения как пришёл с сервера.
    /// </summary>
    public string Body { get; }

    /// <summary>
    /// Автор сообщения — клиент.
    /// </summary>
    public bool IsCustomer { get; }

    /// <summary>
    /// Автор сообщения — оператор.
    /// </summary>
    public bool IsOperator { get; }

    /// <summary>
    /// Подпись автора: «Клиент: Ева Клиентова» или «Оператор: Админ Поддержки».
    /// </summary>
    public string AuthorLabel { get; }

    /// <summary>
    /// Время сообщения: «10 дек. 10:05».
    /// </summary>
    public string TimeText { get; }

    /// <summary>
    /// Автор из ответа API: нужен ViewModel для сверки ленты без учёта подписей.
    /// </summary>
    internal SupportMessageSender Sender { get; }

    /// <summary>
    /// Момент сообщения из ответа API: участвует в сверке ленты.
    /// </summary>
    internal DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// Имя клиента, с которым собрана подпись: смена имени пересобирает и ленту.
    /// </summary>
    internal string CustomerName { get; }

    /// <summary>
    /// Совпадает ли строка с сообщением API поля в поля.
    /// </summary>
    /// <remarks>
    /// Сравниваются идентификатор, автор, момент, текст, снимок автора-оператора
    /// (наличие, идентификатор, email и полное имя) и имя клиента. Сравнение строк
    /// порядковое: это идентификаторы и имена, а не текст для человека. Смена автора
    /// меняет подпись, поэтому лента пересобирается, хоть текст и не изменился.
    /// </remarks>
    /// <param name="message">Сообщение из нового ответа сервера.</param>
    /// <param name="customerName">Имя клиента, с которым сейчас показывается лента.</param>
    /// <returns><c>true</c>, если строка не изменилась.</returns>
    internal bool Matches(AdminSupportMessageResponse message, string customerName) =>
        Id == message.Id
        && Sender == message.Sender
        && CreatedAt == message.CreatedAt
        && string.Equals(Body, message.Body, StringComparison.Ordinal)
        && string.Equals(CustomerName, customerName, StringComparison.Ordinal)
        && SameAuthor(message.Author);

    /// <summary>
    /// Совпадает ли снимок автора с автором нового ответа.
    /// </summary>
    /// <param name="author">Автор из нового ответа; <c>null</c> — аккаунт удалён.</param>
    /// <returns><c>true</c>, если автор тот же.</returns>
    private bool SameAuthor(AdminSupportMessageAuthorResponse? author)
    {
        if (_hasAuthor != (author is not null))
        {
            return false;
        }

        return author is null
            || (_authorId == author.Id
                && string.Equals(_authorEmail, author.Email, StringComparison.Ordinal)
                && string.Equals(_authorFullName, author.FullName, StringComparison.Ordinal));
    }
}
