namespace BarberSearch.Application.SupportRequests;

/// <summary>
/// Настройки поддержки — секция конфигурации <c>Support</c>.
/// </summary>
/// <remarks>
/// <para>
/// Заполняется композиционным корнем Web после проверки диапазонов в <c>StartupSettings</c>
/// и регистрируется синглтоном. Application не знает ни <c>IConfiguration</c>, ни
/// <c>IOptions</c>.
/// </para>
/// <para>
/// <see cref="TelegramChatId"/> — идентификатор чата или группы поддержки; <c>0</c> (пустое
/// или отсутствующее значение) выключает пинг. Отрицательные значения — штатные id групп
/// Telegram. Токен бота остаётся в секции <c>Telegram</c> и сюда не попадает.
/// </para>
/// </remarks>
public sealed record SupportOptions
{
    /// <summary>Имя секции конфигурации: <c>Support</c>.</summary>
    public const string SECTION = "Support";

    /// <summary>Ретенция закрытых обращений по умолчанию: 365 дней.</summary>
    public const int DEFAULT_RETENTION_DAYS = 365;

    /// <summary>Интервал фоновой очистки по умолчанию: 60 минут.</summary>
    public const int DEFAULT_CLEANUP_INTERVAL_MINUTES = 60;

    /// <summary>
    /// Чат поддержки в Telegram; <c>Support:TelegramChatId</c>. <c>0</c> — пинг выключен.
    /// </summary>
    public long TelegramChatId { get; init; }

    /// <summary>
    /// Сколько дней хранить закрытые обращения; <c>Support:RetentionDays</c>, по умолчанию 365.
    /// Активные обращения не удаляются никогда.
    /// </summary>
    public int RetentionDays { get; init; } = DEFAULT_RETENTION_DAYS;

    /// <summary>
    /// Интервал фоновой очистки в минутах; <c>Support:CleanupIntervalMinutes</c>, по умолчанию 60.
    /// </summary>
    public int CleanupIntervalMinutes { get; init; } = DEFAULT_CLEANUP_INTERVAL_MINUTES;

    /// <summary>Включён ли Telegram-пинг оператору.</summary>
    public bool IsTelegramPingEnabled => TelegramChatId != 0;

    /// <summary>Печатает только несекретные флаги и интервалы.</summary>
    public override string ToString()
        => $"SupportOptions {{ TelegramPingEnabled = {IsTelegramPingEnabled}, "
            + $"RetentionDays = {RetentionDays}, CleanupIntervalMinutes = {CleanupIntervalMinutes} }}";
}
