using Asp.Versioning;
using BarberSearch.Application.Abstractions;
using BarberSearch.Application.TelegramNotifications.CreateClientTelegramLink;
using BarberSearch.Application.TelegramNotifications.GetClientTelegramSettings;
using BarberSearch.Application.TelegramNotifications.UnlinkClientTelegram;
using BarberSearch.Contracts.Notifications;
using BarberSearch.Contracts.Notifications.CreateTelegramLink;
using BarberSearch.Web.Auth;
using BarberSearch.Web.Common;
using BarberSearch.Web.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BarberSearch.Web.Controllers;

/// <summary>
/// Клиентский Telegram-канал уведомлений: состояние, выдача кода привязки и отвязка.
/// </summary>
/// <remarks>
/// <para>
/// Маршрут закрыт обычной аутентификацией: уведомления о записях может получать любой
/// пользователь сайта — клиент, мастер или администратор, все они бывают клиентами.
/// Владелец настроек — текущий пользователь из сессии, поэтому идентификатора в пути нет.
/// </para>
/// <para>
/// <c>GET</c> строку настроек не создаёт: отсутствие строки — нормальное состояние, клиент
/// видит значения по умолчанию. <c>POST .../link</c> при выключенном глобальном флаге код
/// выдаёт (доставка до включения не идёт), при ненастроенном боте — <c>409
/// notification.telegram.notConfigured</c>, при уже привязанном чате — <c>409
/// notification.telegram.alreadyLinked</c>. <c>POST .../unlink</c> идемпотентен и отвечает
/// <c>204</c>.
/// </para>
/// <para>
/// Cookie-мутации проходят через глобальный antiforgery-фильтр: клиент обязан прислать
/// <c>X-CSRF-TOKEN</c>. Bearer-клиент ambient-учётных данных не имеет и фильтром пропускается.
/// </para>
/// </remarks>
[ApiController]
[Route("api/v{version:apiVersion}/users/me/telegram")]
[ApiVersion(ApiVersions.V1)]
[Authorize]
public sealed class UserTelegramController : ApiController
{
    /// <summary>
    /// Возвращает состояние клиентского Telegram-канала текущего пользователя.
    /// </summary>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpGet]
    public async Task<ActionResult<ClientTelegramSettingsResponse>> Get(
        [FromServices] IQueryHandler<ClientTelegramSettingsResponse, GetClientTelegramSettingsQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetClientTelegramSettingsQuery(),
            cancellationToken));

    /// <summary>
    /// Выдаёт одноразовый клиентский код привязки и ссылку на бота.
    /// </summary>
    /// <remarks>
    /// Код — 33 символа <c>C…</c>, живёт 10 минут; повторная выдача заменяет прежний код.
    /// </remarks>
    /// <param name="handler">Обработчик команды.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpPost("link")]
    public async Task<ActionResult<TelegramLinkResponse>> CreateLink(
        [FromServices] ICommandHandler<TelegramLinkResponse, CreateClientTelegramLinkCommand> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new CreateClientTelegramLinkCommand(),
            cancellationToken));

    /// <summary>
    /// Отвязывает клиентский чат Telegram. Идемпотентно: отсутствие привязки — успех.
    /// </summary>
    /// <param name="handler">Обработчик команды.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpPost("unlink")]
    public async Task<IActionResult> Unlink(
        [FromServices] ICommandHandler<UnlinkClientTelegramCommand> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new UnlinkClientTelegramCommand(),
            cancellationToken));
}
