namespace BarberSearch.Contracts.Notifications;

/// <summary>
/// Состояние клиентского Telegram-канала текущего пользователя.
/// </summary>
/// <remarks>
/// <para>
/// Идентификатор чата наружу не отдаётся: клиенту достаточно <see cref="TelegramLinked"/> и
/// <see cref="TelegramLinkedAt"/>, а сам chatId — внутренняя деталь канала.
/// <see cref="BotConfigured"/> говорит, настроен ли бот на сервере, а
/// <see cref="NotificationsEnabled"/> — включён ли канал глобально; интерфейс не показывает
/// рабочую кнопку «Подключить», когда одно из значений равно <c>false</c>.
/// </para>
/// <para>
/// Строки настроек может не быть (пользователь ещё не запрашивал код) — тогда отдаются
/// значения по умолчанию, а строка не создаётся.
/// </para>
/// </remarks>
/// <param name="TelegramLinked">Привязан ли чат Telegram.</param>
/// <param name="TelegramLinkedAt">Когда чат привязан; <c>null</c> — не привязан.</param>
/// <param name="BotConfigured">Настроен ли бот Telegram на сервере (токен и имя бота заданы).</param>
/// <param name="NotificationsEnabled">Включён ли Telegram-канал уведомлений на сервере.</param>
public record ClientTelegramSettingsResponse(
    bool TelegramLinked,
    DateTimeOffset? TelegramLinkedAt,
    bool BotConfigured,
    bool NotificationsEnabled);
