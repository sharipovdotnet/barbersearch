namespace BarberSearch.Infrastructure.Telegram;

/// <summary>
/// Способ получения обновлений Telegram: вебхук (по умолчанию) или исходящий polling.
/// </summary>
public enum TelegramUpdateMode
{
    /// <summary>
    /// Telegram присылает обновления на публичный вебхук; поведение прежнее.
    /// </summary>
    Webhook,

    /// <summary>
    /// Приложение само вызывает <c>getUpdates</c>; входящий вебхук не нужен.
    /// </summary>
    Polling
}
