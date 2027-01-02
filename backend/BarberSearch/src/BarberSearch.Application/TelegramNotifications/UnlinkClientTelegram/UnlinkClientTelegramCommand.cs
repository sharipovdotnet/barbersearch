using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.TelegramNotifications.UnlinkClientTelegram;

/// <summary>
/// Команда отвязки клиентского чата Telegram у текущего пользователя.
/// </summary>
public sealed record UnlinkClientTelegramCommand : ICommand;
