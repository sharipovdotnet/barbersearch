using BarberSearch.Domain;

namespace BarberSearch.Application.TelegramNotifications;

/// <summary>
/// Настройки Telegram-канала уведомлений — секция конфигурации <c>TelegramNotifications</c>.
/// </summary>
/// <remarks>
/// <para>
/// Заполняется композиционным корнем Web (после проверки диапазонов в <c>StartupSettings</c>)
/// и регистрируется синглтоном. Application не знает ни <c>IConfiguration</c>, ни
/// <c>IOptions</c>: обработчики получают готовый объект.
/// </para>
/// <para>
/// <see cref="Enabled"/> по умолчанию <c>false</c> — до поправки Политики конфиденциальности
/// (152-ФЗ: Telegram — сторонний обработчик) канал не должен работать в бою. Флаг независим
/// от <c>Push:Enabled</c> и <c>Reminders:Enabled</c>: это отдельный канал со своей очередью.
/// Без настроенного бота (<c>Telegram:BotToken</c>/<c>BotUsername</c>) воркер и постановка
/// событий — no-op, строки не создаются.
/// </para>
/// </remarks>
public sealed record TelegramNotificationsOptions
{
    /// <summary>
    /// Имя секции конфигурации: <c>TelegramNotifications</c>.
    /// </summary>
    public const string SECTION = "TelegramNotifications";

    /// <summary>
    /// Интервал тика по умолчанию, секунды.
    /// </summary>
    public const int DEFAULT_INTERVAL_SECONDS = 60;

    /// <summary>
    /// Размер пачки доставки по умолчанию.
    /// </summary>
    public const int DEFAULT_BATCH_SIZE = 20;

    /// <summary>
    /// Бюджет попыток доставки по умолчанию.
    /// </summary>
    public const int DEFAULT_MAX_ATTEMPTS = Constants.MAX_NOTIFICATION_DELIVERY_ATTEMPTS;

    /// <summary>
    /// Ретенция строк очереди по умолчанию: 30 дней.
    /// </summary>
    public const int DEFAULT_RETENTION_DAYS = 30;

    /// <summary>
    /// Фиксированное окно напоминания клиенту: за 60 минут до визита.
    /// </summary>
    /// <remarks>
    /// Это окно создания, а не текст сообщения: текст «Через час…» зафиксирован продуктом,
    /// поэтому отдельного <c>LeadMinutes</c> в конфигурации нет.
    /// </remarks>
    public const int REMINDER_LEAD_MINUTES = 60;

    /// <summary>
    /// Включён ли Telegram-канал. По умолчанию выключен: ни строк, ни отправок.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// Интервал тика в секундах; <c>TelegramNotifications:IntervalSeconds</c>, по умолчанию 60.
    /// </summary>
    public int IntervalSeconds { get; init; } = DEFAULT_INTERVAL_SECONDS;

    /// <summary>
    /// Размер пачки доставки за тик; <c>TelegramNotifications:BatchSize</c>, по умолчанию 20.
    /// </summary>
    public int BatchSize { get; init; } = DEFAULT_BATCH_SIZE;

    /// <summary>
    /// Бюджет попыток доставки; <c>TelegramNotifications:MaxAttempts</c>, по умолчанию 5.
    /// </summary>
    /// <remarks>
    /// Доменный предел — <c>Constants.MAX_NOTIFICATION_DELIVERY_ATTEMPTS</c> (5); большее
    /// значение конфигурации ограничивается им.
    /// </remarks>
    public int MaxAttempts { get; init; } = DEFAULT_MAX_ATTEMPTS;

    /// <summary>
    /// Ретенция строк очереди в днях; <c>TelegramNotifications:RetentionDays</c>, по умолчанию 30.
    /// </summary>
    public int RetentionDays { get; init; } = DEFAULT_RETENTION_DAYS;
}
