using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.Notifications.CreateTelegramLink;

namespace BarberSearch.Application.TelegramNotifications.CreateClientTelegramLink;

/// <summary>
/// Команда выдачи одноразового клиентского кода привязки Telegram.
/// </summary>
/// <remarks>
/// Параметров нет: код выдаётся текущему пользователю из сессии. Операция не привязывает
/// чат сама — чат привяжет вебхук бота, когда пользователь откроет ссылку.
/// </remarks>
public sealed record CreateClientTelegramLinkCommand : ICommand;
