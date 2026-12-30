using System.Globalization;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Formatting;

/// <summary>
/// Тексты чата поддержки: тема, статус, автор, время сообщения, даты истории и превью.
/// </summary>
/// <remarks>
/// <para>
/// Подписи взяты из веба (<c>frontend/src/lib/support.ts</c>,
/// <c>frontend/src/components/account/support-chat.tsx</c>): значения API остаются английскими,
/// русская подпись живёт здесь и переводится через <see cref="Loc.T(string)"/>.
/// </para>
/// <para>
/// У обращения поддержки нет салона, поэтому моменты показываются в поясе, переданном
/// экраном (обычно <see cref="TimeZoneInfo.Local"/>), а <c>null</c> означает UTC — как у
/// <see cref="BookingText"/> и <see cref="ReviewText"/>. Формат «10 дек. 10:05» повторяет
/// <c>formatShortDateTime</c> веба; культура — выбранный язык интерфейса, а не настройки
/// телефона, поэтому <c>ru-RU</c> и <c>en-GB</c> дают одинаковый результат на любой машине.
/// </para>
/// </remarks>
public static class SupportText
{
    /// <summary>
    /// Предел текста сообщения — тот же, что проверяет домен (1..2000 после trim).
    /// </summary>
    public const int MessageMaxLength = 2000;

    /// <summary>
    /// Размер страницы истории — значение по умолчанию сервера и веба.
    /// </summary>
    public const int HistoryPageSize = 10;

    /// <summary>
    /// Наибольшее число, которое бейдж показывает цифрами; дальше — «+».
    /// </summary>
    public const int BadgeCap = 99;

    /// <summary>
    /// Тема обращения по умолчанию: «Другое» — последней в порядке чипов UI.
    /// </summary>
    public static SupportTopic DefaultTopic => SupportTopic.Other;

    /// <summary>
    /// Подписи тем; значения API остаются английскими.
    /// </summary>
    private static readonly Dictionary<SupportTopic, string> Topics = new()
    {
        [SupportTopic.Booking] = "Запись",
        [SupportTopic.Payment] = "Оплата",
        [SupportTopic.Account] = "Аккаунт",
        [SupportTopic.Other] = "Другое",
    };

    /// <summary>
    /// Подписи статусов; значения API остаются английскими.
    /// </summary>
    private static readonly Dictionary<SupportRequestStatus, string> Statuses = new()
    {
        [SupportRequestStatus.AwaitingSupport] = "Ожидает ответа поддержки",
        [SupportRequestStatus.AwaitingCustomer] = "Ожидает ответа клиента",
        [SupportRequestStatus.Closed] = "Закрыто",
    };

    /// <summary>
    /// Подписи статусов для кабинета клиента и мастера (сторона заявителя):
    /// <see cref="SupportRequestStatus.AwaitingCustomer"/> — ход за пользователем.
    /// Очередь и карточка поддержки в админке остаются на <see cref="Statuses"/>.
    /// </summary>
    private static readonly Dictionary<SupportRequestStatus, string> RequesterStatuses = new()
    {
        [SupportRequestStatus.AwaitingSupport] = "Ожидает ответа поддержки",
        [SupportRequestStatus.AwaitingCustomer] = "Ожидает вашего ответа",
        [SupportRequestStatus.Closed] = "Закрыто",
    };

    /// <summary>
    /// Подписи автора сообщения; значения API остаются английскими.
    /// </summary>
    private static readonly Dictionary<SupportMessageSender, string> Senders = new()
    {
        [SupportMessageSender.Customer] = "Вы",
        [SupportMessageSender.Operator] = "Поддержка",
    };

    /// <summary>
    /// Подпись темы обращения.
    /// </summary>
    /// <param name="topic">Тема из ответа API.</param>
    /// <returns>Подпись; неизвестное значение показывается как есть.</returns>
    public static string Topic(SupportTopic topic) =>
        Loc.T(Topics.TryGetValue(topic, out var text) ? text : topic.ToString());

    /// <summary>
    /// Подпись статуса обращения.
    /// </summary>
    /// <param name="status">Статус из ответа API.</param>
    /// <returns>Подпись; неизвестный статус показывается как есть.</returns>
    public static string Status(SupportRequestStatus status) =>
        Loc.T(Statuses.TryGetValue(status, out var text) ? text : status.ToString());

    /// <summary>
    /// Подпись статуса обращения для заявителя (клиент или мастер).
    /// </summary>
    /// <param name="status">Статус из ответа API.</param>
    /// <returns>Подпись; неизвестный статус показывается как есть.</returns>
    public static string RequesterStatus(SupportRequestStatus status) =>
        Loc.T(RequesterStatuses.TryGetValue(status, out var text) ? text : status.ToString());

    /// <summary>
    /// Подпись автора сообщения: «Вы» или «Поддержка».
    /// </summary>
    /// <param name="sender">Автор из ответа API.</param>
    /// <returns>Подпись; неизвестный автор показывается как есть.</returns>
    public static string Sender(SupportMessageSender sender) =>
        Loc.T(Senders.TryGetValue(sender, out var text) ? text : sender.ToString());

    /// <summary>
    /// Время сообщения: «10:05».
    /// </summary>
    /// <param name="createdAt">Момент из ответа API.</param>
    /// <param name="timeZone">Пояс показа; <c>null</c> — UTC.</param>
    /// <returns>Время в круглосуточном формате.</returns>
    public static string MessageTime(DateTimeOffset createdAt, TimeZoneInfo? timeZone) =>
        SalonClock.FormatTime(createdAt, timeZone);

    /// <summary>
    /// Короткие дата и время: «10 дек. 10:05» / «10 Dec 10:05».
    /// </summary>
    /// <remarks>
    /// Повторяет <c>formatShortDateTime</c> веба: день и сокращённый месяц, затем время.
    /// Год не выводится — история обращений живёт в пределах последних месяцев.
    /// </remarks>
    /// <param name="instant">Момент из ответа API.</param>
    /// <param name="timeZone">Пояс показа; <c>null</c> — UTC.</param>
    /// <returns>Дата и время одной строкой.</returns>
    public static string ShortDateTime(DateTimeOffset instant, TimeZoneInfo? timeZone)
    {
        var local = timeZone is null ? instant.ToUniversalTime() : SalonClock.ToLocal(instant, timeZone);

        return string.Concat(
            local.ToString("d MMM", Loc.Culture),
            " ",
            local.ToString("HH:mm", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Строка истории «Создано 10 дек. 10:05».
    /// </summary>
    /// <param name="createdAt">Когда обращение создано.</param>
    /// <param name="timeZone">Пояс показа; <c>null</c> — UTC.</param>
    /// <returns>Подпись с датой и временем.</returns>
    public static string HistoryCreated(DateTimeOffset createdAt, TimeZoneInfo? timeZone) =>
        Loc.T("Создано {0}", ShortDateTime(createdAt, timeZone));

    /// <summary>
    /// Строка истории «Обновлено 10 дек. 10:05».
    /// </summary>
    /// <param name="lastMessageAt">Когда пришло последнее сообщение.</param>
    /// <param name="timeZone">Пояс показа; <c>null</c> — UTC.</param>
    /// <returns>Подпись с датой и временем.</returns>
    public static string HistoryUpdated(DateTimeOffset lastMessageAt, TimeZoneInfo? timeZone) =>
        Loc.T("Обновлено {0}", ShortDateTime(lastMessageAt, timeZone));

    /// <summary>
    /// Префикс превью истории: «Вы: » или «Поддержка: ».
    /// </summary>
    /// <param name="sender">Автор последнего сообщения.</param>
    /// <returns>Подпись автора с двоеточием и пробелом.</returns>
    public static string PreviewPrefix(SupportMessageSender sender) =>
        string.Concat(Sender(sender), ": ");

    /// <summary>
    /// Превью последнего сообщения строки истории: «Поддержка: Оплата прошла».
    /// </summary>
    /// <param name="summary">Строка истории из ответа API.</param>
    /// <returns>Автор и текст последнего сообщения.</returns>
    public static string Preview(SupportRequestSummaryResponse summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        return string.Concat(
            PreviewPrefix(summary.LastMessageSender),
            summary.LastMessagePreview);
    }

    /// <summary>
    /// Число для бейджа: до <see cref="BadgeCap"/> включительно цифрами, дальше «99+»;
    /// отрицательное число прижимается к нулю.
    /// </summary>
    /// <remarks>
    /// Правило повторяет <see cref="AdminText.BadgeCount"/> и
    /// <see cref="BarberProfileText.BadgeCount"/>: цифра в кружке не должна растить кружок.
    /// Культура — инвариантная, чтобы бейдж не зависел от настроек телефона.
    /// </remarks>
    /// <param name="count">Число непрочитанных.</param>
    /// <returns>Подпись бейджа.</returns>
    public static string BadgeCount(int count) => count > BadgeCap
        ? string.Concat(
            BadgeCap.ToString(CultureInfo.InvariantCulture),
            "+")
        : Math.Max(count, 0).ToString(CultureInfo.InvariantCulture);
}
