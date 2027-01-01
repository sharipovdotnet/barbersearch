using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.TelegramNotifications.CreateDueTelegramNotifications;

/// <summary>
/// Команда тика создания Telegram-напоминаний клиентам.
/// </summary>
public sealed record CreateDueTelegramNotificationsCommand : ICommand;
