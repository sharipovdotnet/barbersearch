using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.Notifications;

namespace BarberSearch.Application.TelegramNotifications.GetClientTelegramSettings;

/// <summary>
/// Запрос настроек клиентского Telegram-канала текущего пользователя.
/// </summary>
/// <remarks>
/// Параметров нет: владелец настроек — пользователь из сессии. Отсутствие строки настроек —
/// нормальное состояние: обработчик отдаёт значения по умолчанию и строку не создаёт.
/// </remarks>
public sealed record GetClientTelegramSettingsQuery : IQuery<ClientTelegramSettingsResponse>;
