namespace BarberSearch.Application.TelegramNotifications.CleanupTelegramNotifications;

/// <summary>
/// Итог уборки очереди Telegram.
/// </summary>
/// <param name="Deleted">Сколько строк удалено.</param>
public sealed record CleanupTelegramNotificationsResult(int Deleted);
