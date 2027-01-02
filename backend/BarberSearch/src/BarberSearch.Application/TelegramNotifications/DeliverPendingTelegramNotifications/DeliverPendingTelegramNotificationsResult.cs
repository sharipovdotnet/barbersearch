namespace BarberSearch.Application.TelegramNotifications.DeliverPendingTelegramNotifications;

/// <summary>
/// Итог тика доставки Telegram-уведомлений.
/// </summary>
/// <param name="Sent">Сколько сообщений принято Telegram.</param>
/// <param name="Skipped">Сколько пропущено окончательно.</param>
/// <param name="Failed">Сколько неудачных попыток записано (с повтором или уже исчерпанных).</param>
public sealed record DeliverPendingTelegramNotificationsResult(int Sent, int Skipped, int Failed);
