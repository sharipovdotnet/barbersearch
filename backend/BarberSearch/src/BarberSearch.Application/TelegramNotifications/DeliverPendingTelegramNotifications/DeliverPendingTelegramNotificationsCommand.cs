using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.TelegramNotifications.DeliverPendingTelegramNotifications;

/// <summary>
/// Команда тика доставки Telegram-уведомлений.
/// </summary>
public sealed record DeliverPendingTelegramNotificationsCommand : ICommand;
