using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.ViewModels.Support;

/// <summary>
/// Строка истории закрытых обращений: тема, статус, даты и превью последнего сообщения.
/// </summary>
/// <remarks>
/// Подписи и даты собираются <see cref="SupportText"/> в поясе устройства: у обращения нет
/// салона, и UTC на телефоне выглядел бы случайным. Превью уже включает автора с двоеточием
/// («Вы: …» / «Поддержка: …»), поэтому отдельного конвертера разметке не нужно.
/// </remarks>
public sealed class SupportHistoryItem
{
    /// <summary>
    /// Создаёт строку истории из краткого ответа API.
    /// </summary>
    /// <param name="summary">Строка истории из ответа сервера.</param>
    /// <param name="timeZone">Пояс показа; <c>null</c> — UTC.</param>
    public SupportHistoryItem(SupportRequestSummaryResponse summary, TimeZoneInfo? timeZone = null)
    {
        ArgumentNullException.ThrowIfNull(summary);

        Id = summary.Id;
        TopicLabel = SupportText.Topic(summary.Topic);
        StatusLabel = SupportText.RequesterStatus(summary.Status);
        CreatedText = SupportText.HistoryCreated(summary.CreatedAt, timeZone);
        UpdatedText = SupportText.HistoryUpdated(summary.LastMessageAt, timeZone);
        PreviewText = SupportText.Preview(summary);
    }

    /// <summary>
    /// Идентификатор обращения: по нему открывается деталь и дедуплицируется история.
    /// </summary>
    public Guid Id { get; }

    /// <summary>
    /// Подпись темы: «Запись», «Оплата», «Аккаунт» или «Другое».
    /// </summary>
    public string TopicLabel { get; }

    /// <summary>
    /// Подпись статуса обращения.
    /// </summary>
    public string StatusLabel { get; }

    /// <summary>
    /// Строка «Создано 10 дек. 10:05».
    /// </summary>
    public string CreatedText { get; }

    /// <summary>
    /// Строка «Обновлено 10 дек. 10:05».
    /// </summary>
    public string UpdatedText { get; }

    /// <summary>
    /// Превью последнего сообщения с подписью автора.
    /// </summary>
    public string PreviewText { get; }
}
