namespace BarberSearch.Application.TelegramNotifications.CreateDueTelegramNotifications;

/// <summary>
/// Итог тика создания Telegram-напоминаний.
/// </summary>
/// <param name="Created">Сколько строк очереди вставлено.</param>
/// <param name="SkippedLate">Сколько визитов пропущено как запоздавшие для окна напоминания.</param>
public sealed record CreateDueTelegramNotificationsResult(int Created, int SkippedLate);
