using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.TelegramNotifications.CleanupTelegramNotifications;

/// <summary>
/// Команда суточной уборки старых строк очереди Telegram.
/// </summary>
public sealed record CleanupTelegramNotificationsCommand : ICommand;
