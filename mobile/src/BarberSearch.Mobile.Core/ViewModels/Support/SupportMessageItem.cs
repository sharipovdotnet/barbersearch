using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.ViewModels.Support;

/// <summary>
/// Сообщение поддержки для ленты: текст, подпись автора, время и сторона пузыря.
/// </summary>
/// <remarks>
/// Значения автора и времени форматируются <see cref="SupportText"/> в поясе, переданном
/// экраном (обычно <see cref="TimeZoneInfo.Local"/>): у обращения нет салона, поэтому
/// показывается время устройства. <see cref="IsCustomer"/> даёт разметке сторону пузыря без
/// конвертера.
/// </remarks>
public sealed class SupportMessageItem
{
    /// <summary>
    /// Создаёт строку ленты из сообщения API.
    /// </summary>
    /// <param name="message">Сообщение из ответа сервера.</param>
    /// <param name="timeZone">Пояс показа; <c>null</c> — UTC.</param>
    public SupportMessageItem(SupportMessageResponse message, TimeZoneInfo? timeZone = null)
    {
        ArgumentNullException.ThrowIfNull(message);

        Id = message.Id;
        Sender = message.Sender;
        Body = message.Body;
        CreatedAt = message.CreatedAt;
        IsCustomer = message.Sender == SupportMessageSender.Customer;
        AuthorLabel = SupportText.Sender(message.Sender);
        TimeText = SupportText.MessageTime(message.CreatedAt, timeZone);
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
    /// Подпись автора: «Вы» или «Поддержка».
    /// </summary>
    public string AuthorLabel { get; }

    /// <summary>
    /// Время сообщения в формате «10:05».
    /// </summary>
    public string TimeText { get; }

    /// <summary>
    /// Автор — клиент: пузырь справа, иначе слева.
    /// </summary>
    public bool IsCustomer { get; }

    /// <summary>
    /// Автор из ответа API: нужен ViewModel для сверки сообщений без учёта подписей.
    /// </summary>
    internal SupportMessageSender Sender { get; }

    /// <summary>
    /// Момент сообщения из ответа API: участвует в сверке ленты.
    /// </summary>
    internal DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// Совпадает ли строка с сообщением API поля в поля.
    /// </summary>
    /// <param name="message">Сообщение из нового ответа сервера.</param>
    /// <returns><c>true</c>, если строка не изменилась.</returns>
    internal bool Matches(SupportMessageResponse message) =>
        Id == message.Id
        && Sender == message.Sender
        && CreatedAt == message.CreatedAt
        && string.Equals(Body, message.Body, StringComparison.Ordinal);
}
