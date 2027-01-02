using BarberSearch.Application.Notifications;
using BarberSearch.Application.Push;
using BarberSearch.Domain.Push;
using BarberSearch.Domain.TelegramNotifications;

namespace BarberSearch.Application.TelegramNotifications;

/// <summary>
/// Русские тексты Telegram-уведомлений клиенту и мастеру.
/// </summary>
/// <remarks>
/// <para>
/// Клиентские виды 1–8 переиспользуют тексты <see cref="PushMessages"/> байт в байт: заголовок
/// и тело собираются через <see cref="PushNotification"/>, созданный из снимка строки Telegram.
/// Мастерские виды 9–10 используют те же push-тексты с <c>customerName: null</c> — заголовок
/// деградирует до «Новая запись» / «Запись отменена», а имя клиента в Telegram не попадает.
/// Строка сообщения — заголовок, тело и ссылка, разделённые переводом строки; <c>parse_mode</c>
/// не используется.
/// </para>
/// <para>
/// Персональных данных клиента в тексте нет и быть не может (152-ФЗ): только салон, мастер,
/// услуга, время и ссылка. Имени клиента в текстах для мастера нет, телефон, заметка и
/// причина отмены не передаются вовсе. Пустая ссылка не даётся: вызывающий передаёт готовые
/// <c>accountUrl</c>/<c>barberUrl</c> (см. <see cref="NotificationMessages"/>).
/// </para>
/// </remarks>
public static class TelegramNotificationMessages
{
    /// <summary>
    /// Префикс строки ссылки в сообщении.
    /// </summary>
    public const string LINK_LINE_PREFIX = "Открыть кабинет: ";

    /// <summary>
    /// Разделитель заголовка, тела и ссылки.
    /// </summary>
    public const string LINE_SEPARATOR = "\n";

    /// <summary>
    /// Собирает текст сообщения для вида уведомления.
    /// </summary>
    /// <param name="notification">Строка очереди Telegram.</param>
    /// <param name="now">Текущий момент в UTC — для слов «сегодня»/«завтра».</param>
    /// <param name="accountUrl">Ссылка клиентского кабинета (<c>{PublicUrl}/account</c>).</param>
    /// <param name="barberUrl">Ссылка кабинета мастера (<c>{PublicUrl}/barber</c>).</param>
    public static string For(
        TelegramNotification notification,
        DateTimeOffset now,
        string accountUrl,
        string barberUrl)
    {
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(barberUrl);

        var pushKind = BookingNotificationPolicy.ToPushKind(notification.Kind);

        // Текст не собирается руками: он берётся из того же PushMessages, что и push,
        // поэтому формулировки, «сегодня/завтра» и пояс салона не могут разойтись.
        var push = PushNotification.Create(
            pushKind,
            notification.UserId,
            notification.BookingId,
            notification.StartAt,
            notification.SalonName,
            notification.BarberName,
            notification.ServiceName,
            notification.SalonTimeZoneId);
        if (push.IsFailure)
        {
            throw new InvalidOperationException(
                "A Telegram notification snapshot cannot be mapped to a push message.");
        }

        var message = PushMessages.For(push.Value, now);
        var url = BookingNotificationPolicy.IsBarberKind(notification.Kind)
            ? barberUrl
            : accountUrl;

        return message.Title
               + LINE_SEPARATOR
               + message.Body
               + LINE_SEPARATOR
               + LINK_LINE_PREFIX
               + url;
    }
}
