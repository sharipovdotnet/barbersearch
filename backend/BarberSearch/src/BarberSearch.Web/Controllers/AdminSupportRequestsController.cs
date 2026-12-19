using Asp.Versioning;
using BarberSearch.Application.Abstractions;
using BarberSearch.Application.SupportRequests;
using BarberSearch.Application.SupportRequests.Admin.CloseSupportRequest;
using BarberSearch.Application.SupportRequests.Admin.GetAdminSupportRequest;
using BarberSearch.Application.SupportRequests.Admin.GetAdminSupportRequests;
using BarberSearch.Application.SupportRequests.Admin.MarkAdminSupportRequestRead;
using BarberSearch.Application.SupportRequests.Admin.ReopenSupportRequest;
using BarberSearch.Application.SupportRequests.Admin.SendAdminSupportMessage;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Web.Auth;
using BarberSearch.Web.Common;
using BarberSearch.Web.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BarberSearch.Web.Controllers;

/// <summary>
/// Администраторская очередь поддержки: список, карточка, ответ, прочтение, закрытие и
/// переоткрытие обращений.
/// </summary>
/// <remarks>
/// <para>
/// Все действия закрыты политикой <c>AdminOnly</c>: клиент и барбер получают <c>403</c>,
/// аноним — <c>401</c>. Отдельной роли оператора нет — оператор это существующий
/// администратор, вошедший под своим аккаунтом. В ответах есть email и имя клиента и контекст
/// его последних броней, поэтому других потребителей у этих эндпоинтов быть не должно.
/// </para>
/// <para>
/// <c>POST</c> — cookie-мутации: глобальный antiforgery-фильтр требует <c>X-CSRF-TOKEN</c>
/// для cookie-клиента. Коды ошибок — семья <c>support.*</c>, без отдельного префикса
/// <c>admin.support.*</c>.
/// </para>
/// </remarks>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/v{version:apiVersion}/admin/support")]
[ApiVersion(ApiVersions.V1)]
public class AdminSupportRequestsController : ApiController
{
    /// <summary>
    /// Возвращает страницу очереди обращений: фильтр статуса и keyset-пагинация.
    /// </summary>
    /// <param name="status">Фильтр <c>awaiting</c> (по умолчанию), <c>waiting</c>, <c>closed</c> или <c>all</c>.</param>
    /// <param name="cursor">Непрозрачный курсор следующей страницы.</param>
    /// <param name="pageSize">Размер страницы; по умолчанию 20, максимум 100.</param>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpGet("requests")]
    public async Task<ActionResult<PagedResponse<AdminSupportRequestSummaryResponse>>> Get(
        [FromQuery] string? status,
        [FromQuery] string? cursor,
        [FromQuery] int? pageSize,
        [FromServices] IQueryHandler<
            PagedResponse<AdminSupportRequestSummaryResponse>,
            GetAdminSupportRequestsQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetAdminSupportRequestsQuery(status, cursor, pageSize),
            cancellationToken));

    /// <summary>
    /// Возвращает карточку обращения: переписку с авторами, клиента и последние брони.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpGet("requests/{requestId:guid}")]
    public async Task<ActionResult<AdminSupportRequestDetailResponse>> GetById(
        Guid requestId,
        [FromServices] IQueryHandler<
            AdminSupportRequestDetailResponse,
            GetAdminSupportRequestQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetAdminSupportRequestQuery(requestId),
            cancellationToken));

    /// <summary>
    /// Отправляет ответ оператора: <c>201</c> для нового сообщения, <c>200</c> для повтора.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="request">Текст и ключ идемпотентности.</param>
    /// <param name="handler">Обработчик команды.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpPost("requests/{requestId:guid}/messages")]
    public async Task<ActionResult<AdminSupportMessageResponse>> SendMessage(
        Guid requestId,
        [FromBody] SendSupportMessageRequest request,
        [FromServices] ICommandHandler<
            SupportMessageSendResult<AdminSupportMessageResponse>,
            SendAdminSupportMessageCommand> handler,
        CancellationToken cancellationToken)
        => ToSendMessageResult(await handler.Handle(
            new SendAdminSupportMessageCommand(requestId, request),
            cancellationToken));

    /// <summary>
    /// Отмечает обращение прочитанным оператором; <c>204</c>.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="handler">Обработчик команды.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpPost("requests/{requestId:guid}/read")]
    public async Task<ActionResult> MarkRead(
        Guid requestId,
        [FromServices] ICommandHandler<MarkAdminSupportRequestReadCommand> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new MarkAdminSupportRequestReadCommand(requestId),
            cancellationToken));

    /// <summary>
    /// Закрывает обращение и возвращает обновлённую карточку.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="handler">Обработчик команды.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpPost("requests/{requestId:guid}/close")]
    public async Task<ActionResult<AdminSupportRequestDetailResponse>> Close(
        Guid requestId,
        [FromServices] ICommandHandler<
            AdminSupportRequestDetailResponse,
            CloseSupportRequestCommand> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new CloseSupportRequestCommand(requestId),
            cancellationToken));

    /// <summary>
    /// Переоткрывает закрытое обращение и возвращает обновлённую карточку.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="handler">Обработчик команды.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpPost("requests/{requestId:guid}/reopen")]
    public async Task<ActionResult<AdminSupportRequestDetailResponse>> Reopen(
        Guid requestId,
        [FromServices] ICommandHandler<
            AdminSupportRequestDetailResponse,
            ReopenSupportRequestCommand> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new ReopenSupportRequestCommand(requestId),
            cancellationToken));
}
