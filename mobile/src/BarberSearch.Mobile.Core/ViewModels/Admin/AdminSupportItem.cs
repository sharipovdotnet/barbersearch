using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.ViewModels.Admin;

/// <summary>
/// Строка админской очереди обращений в поддержку: клиент, тема, статус, превью и время.
/// </summary>
/// <remarks>
/// <para>
/// Повторяет строку веб-очереди (<c>frontend/src/components/admin/support-list.tsx</c>):
/// имя клиента или email, тема, статус, бейдж непрочитанного, превью последнего сообщения
/// с подписью автора и ожидание/дата обновления. Подписи и время собираются здесь, чтобы
/// разметка не форматировала строки сама.
/// </para>
/// <para>
/// Строка неизменяема: список перечитывается при каждом появлении страницы и после ответа
/// или закрытия, поэтому снимок заменяется новым, а не правится на месте.
/// <see cref="IsAwaitingSupport"/>, <see cref="IsAwaitingCustomer"/> и
/// <see cref="IsClosed"/> — те же статусы обращения, разложенные по флагам; оформление
/// строка не хранит.
/// </para>
/// <para>
/// Время ожидания считается от переданного <c>now</c>: в тесте оно фиксировано, экран
/// передаёт текущие часы. Для статусов вне <see cref="SupportRequestStatus.AwaitingSupport"/>
/// дата берётся в поясе <c>timeZone</c> (обычно устройства), как
/// <c>formatShortDateTime</c> веба.
/// </para>
/// </remarks>
public sealed class AdminSupportItem
{
    /// <summary>
    /// Создаёт строку из краткого ответа API.
    /// </summary>
    /// <param name="summary">Строка очереди из ответа сервера.</param>
    /// <param name="now">Текущий момент для подписи ожидания.</param>
    /// <param name="timeZone">Пояс даты обновления; <c>null</c> — пояс устройства.</param>
    public AdminSupportItem(
        AdminSupportRequestSummaryResponse summary,
        DateTimeOffset now,
        TimeZoneInfo? timeZone = null)
    {
        ArgumentNullException.ThrowIfNull(summary);

        var customer = summary.Customer;

        Summary = summary;
        Id = summary.Id;
        CustomerName = AdminSupportText.CustomerName(customer.FullName, customer.Email);
        CustomerEmail = customer.Email;
        Initials = AdminSupportText.CustomerInitials(customer.FullName, customer.Email);
        TopicLabel = SupportText.Topic(summary.Topic);
        StatusLabel = SupportText.Status(summary.Status);
        IsAwaitingSupport = summary.Status == SupportRequestStatus.AwaitingSupport;
        IsAwaitingCustomer = summary.Status == SupportRequestStatus.AwaitingCustomer;
        IsClosed = summary.Status == SupportRequestStatus.Closed;
        HasUnread = summary.HasUnread;
        PreviewText = string.Concat(
            AdminSupportText.PreviewPrefix(summary.LastMessageSender),
            summary.LastMessagePreview);
        TimeText = IsAwaitingSupport
            ? AdminText.WaitingSince(summary.LastMessageAt, now)
            : SupportText.HistoryUpdated(summary.LastMessageAt, timeZone ?? TimeZoneInfo.Local);
        AccessibilityLabel = BuildAccessibilityLabel();
    }

    /// <summary>
    /// Идентификатор обращения: по нему открывается карточка.
    /// </summary>
    public Guid Id { get; }

    /// <summary>
    /// Исходная строка ответа сервера, из которой собрана эта строка экрана.
    /// </summary>
    /// <remarks>
    /// Нужна для снимка локального кэша: экран хранит готовые подписи, а кэш должен
    /// сохранить сырые данные, чтобы после восстановления строки выглядели так же.
    /// </remarks>
    internal AdminSupportRequestSummaryResponse Summary { get; }

    /// <summary>
    /// Имя клиента для строки: полное имя либо email.
    /// </summary>
    public string CustomerName { get; }

    /// <summary>
    /// Email клиента — вторая строка подписи строки.
    /// </summary>
    public string CustomerEmail { get; }

    /// <summary>
    /// Инициалы для заглушки аватара: «ЕК» или первая буква email.
    /// </summary>
    public string Initials { get; }

    /// <summary>
    /// Подпись темы: «Запись», «Оплата», «Аккаунт» или «Другое».
    /// </summary>
    public string TopicLabel { get; }

    /// <summary>
    /// Подпись статуса обращения.
    /// </summary>
    public string StatusLabel { get; }

    /// <summary>
    /// Обращение ждёт ответа поддержки — рабочая очередь.
    /// </summary>
    public bool IsAwaitingSupport { get; }

    /// <summary>
    /// Обращение ждёт ответа клиента.
    /// </summary>
    public bool IsAwaitingCustomer { get; }

    /// <summary>
    /// Обращение закрыто.
    /// </summary>
    public bool IsClosed { get; }

    /// <summary>
    /// Есть непрочитанные сообщения клиента; <see cref="AccessibilityLabel"/> добавляет
    /// об этом фразу для экранного диктора.
    /// </summary>
    public bool HasUnread { get; }

    /// <summary>
    /// Превью последнего сообщения с подписью автора: «Клиент: Не могу отменить запись».
    /// </summary>
    /// <remarks>
    /// Префикс остаётся и при пустом превью — так строка веба всегда показывает автора, а не
    /// пустую строку без объяснения.
    /// </remarks>
    public string PreviewText { get; }

    /// <summary>
    /// Время строки: «ждёт 3 дня» для очереди ожидания либо «Обновлено 10 дек. 10:05».
    /// </summary>
    public string TimeText { get; }

    /// <summary>
    /// Подпись строки для экранного диктора.
    /// </summary>
    /// <remarks>
    /// Собирается детерминированно: имя клиента, email (только если он отличается от имени
    /// клиента), тема, статус, время и превью через точку с пробелом; пустые части
    /// пропускаются. При <see cref="HasUnread"/> впереди добавляется «Есть непрочитанные
    /// сообщения.», как скрытый текст веба (<c>sr-only</c>): цветная точка диктору не видна.
    /// </remarks>
    public string AccessibilityLabel { get; }

    /// <summary>
    /// Собирает подпись для экранного диктора из уже готовых подписей строки.
    /// </summary>
    private string BuildAccessibilityLabel()
    {
        var body = string.Join(
            ". ",
            new[]
            {
                CustomerName,
                string.Equals(CustomerName, CustomerEmail, StringComparison.Ordinal)
                    ? string.Empty
                    : CustomerEmail,
                TopicLabel,
                StatusLabel,
                TimeText,
                PreviewText,
            }.Where(part => !string.IsNullOrEmpty(part)));

        return HasUnread
            ? string.Concat(Loc.T("Есть непрочитанные сообщения."), " ", body)
            : body;
    }
}
