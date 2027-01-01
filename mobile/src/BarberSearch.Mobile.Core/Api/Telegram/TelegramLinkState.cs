using BarberSearch.Contracts.Notifications;

namespace BarberSearch.Mobile.Core.Api.Telegram;

/// <summary>
/// Состояние привязки Telegram-чата, общее для клиента и мастера.
/// </summary>
/// <remarks>
/// <para>
/// Поля повторяют ответы сервера: у клиента это <c>ClientTelegramSettingsResponse</c>
/// (<c>telegramLinked</c>, <c>telegramLinkedAt</c>, <c>botConfigured</c>,
/// <c>notificationsEnabled</c>), у мастера — те же три поля из настроек напоминаний.
/// Идентификатор чата в состояние не входит: сервер его наружу не отдаёт, и экрану он не
/// нужен.
/// </para>
/// <para>
/// <see cref="NotificationsEnabled"/> у мастера всегда <c>true</c>: старого флага канала у
/// него нет — привязка чата и есть согласие на уведомления (см. <see cref="FromBarberSettings"/>).
/// </para>
/// </remarks>
/// <param name="TelegramLinked">Привязан ли чат Telegram.</param>
/// <param name="TelegramLinkedAt">Когда чат привязан; <c>null</c> — не привязан.</param>
/// <param name="BotConfigured">Настроен ли бот Telegram на сервере.</param>
/// <param name="NotificationsEnabled">Включены ли уведомления в Telegram глобально.</param>
public sealed record TelegramLinkState(
    bool TelegramLinked,
    DateTimeOffset? TelegramLinkedAt,
    bool BotConfigured,
    bool NotificationsEnabled)
{
    /// <summary>
    /// Собирает состояние клиента из контракта <c>GET users/me/telegram</c>.
    /// </summary>
    /// <param name="settings">Ответ <c>ClientTelegramSettingsResponse</c>.</param>
    /// <returns>Состояние привязки для общего экрана.</returns>
    public static TelegramLinkState FromClientSettings(ClientTelegramSettingsResponse settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new TelegramLinkState(
            settings.TelegramLinked,
            settings.TelegramLinkedAt,
            settings.BotConfigured,
            settings.NotificationsEnabled);
    }

    /// <summary>
    /// Собирает состояние мастера из его настроек напоминаний.
    /// </summary>
    /// <remarks>
    /// Отдельной ручки состояния у мастера нет: привязка живёт в тех же настройках, что и
    /// напоминания. Флаг канала ему не нужен — привязка чата уже означает согласие.
    /// </remarks>
    /// <param name="settings">Настройки напоминаний из <c>GET barber/notification-settings</c>.</param>
    /// <returns>Состояние привязки для общего экрана.</returns>
    public static TelegramLinkState FromBarberSettings(NotificationSettingsResponse settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new TelegramLinkState(
            settings.TelegramLinked,
            settings.TelegramLinkedAt,
            settings.BotConfigured,
            NotificationsEnabled: true);
    }
}
