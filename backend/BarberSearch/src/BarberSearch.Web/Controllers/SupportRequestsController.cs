using Asp.Versioning;
using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Application.SupportRequests;
using BarberSearch.Application.SupportRequests.CreateSupportRequest;
using BarberSearch.Application.SupportRequests.GetActiveSupportRequest;
using BarberSearch.Application.SupportRequests.GetSupportRequest;
using BarberSearch.Application.SupportRequests.GetSupportRequests;
using BarberSearch.Application.SupportRequests.GetSupportUnreadCount;
using BarberSearch.Application.SupportRequests.MarkSupportRequestRead;
using BarberSearch.Application.SupportRequests.SendSupportMessage;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Web.Common;
using BarberSearch.Web.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BarberSearch.Web.Controllers;

/// <summary>
/// Клиентский чат поддержки: активное обращение, история, создание, сообщения, прочтение и
/// счётчик непрочитанных.
/// </summary>
/// <remarks>
/// <para>
/// Доступно любой аутентифицированной роли: владелец берётся из <c>sub</c> сессии, а не из
/// тела или URL. Чужое и несуществующее обращение неразличимы — <c>404 support.request.notFound</c>.
/// Клиентские контракты не содержат <c>userId</c>, email и данных оператора.
/// </para>
/// <para>
/// <c>POST</c> — cookie-мутации: глобальный antiforgery-фильтр требует <c>X-CSRF-TOKEN</c>
/// для cookie-клиента; Bearer-клиент проходит без него. Все действия подпадают под общий
/// write-лимитер; отдельных политик здесь нет.
/// </para>
/// </remarks>
[ApiController]
[Authorize]
[Route("api/v{version:apiVersion}/support")]
[ApiVersion(ApiVersions.V1)]
public class SupportRequestsController : ApiController
{
    /// <summary>
    /// Возвращает активное обращение с сообщениями или <c>null</c>.
    /// </summary>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpGet("active")]
    public async Task<ActionResult<ActiveSupportRequestResponse>> GetActive(
        [FromServices] IQueryHandler<
            ActiveSupportRequestResponse,
            GetActiveSupportRequestQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetActiveSupportRequestQuery(),
            cancellationToken));

    /// <summary>
    /// Возвращает историю закрытых обращений: свежие сверху, keyset-пагинация.
    /// </summary>
    /// <param name="cursor">Непрозрачный курсор следующей страницы.</param>
    /// <param name="pageSize">Размер страницы; по умолчанию 10, максимум 100.</param>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpGet("requests")]
    public async Task<ActionResult<PagedResponse<SupportRequestSummaryResponse>>> GetRequests(
        [FromQuery] string? cursor,
        [FromQuery] int? pageSize,
        [FromServices] IQueryHandler<
            PagedResponse<SupportRequestSummaryResponse>,
            GetSupportRequestsQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetSupportRequestsQuery(cursor, pageSize),
            cancellationToken));

    /// <summary>
    /// Создаёт обращение с первым сообщением клиента; <c>201</c> для нового, <c>200</c> с тем же
    /// обращением для повтора по ключу идемпотентности.
    /// </summary>
    /// <param name="request">Тема, текст и ключ идемпотентности.</param>
    /// <param name="handler">Обработчик команды.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpPost("requests")]
    public async Task<ActionResult<SupportRequestDetailResponse>> Create(
        [FromBody] CreateSupportRequestRequest request,
        [FromServices] ICommandHandler<
            CreateResult<SupportRequestDetailResponse>,
            CreateSupportRequestCommand> handler,
        CancellationToken cancellationToken)
        => ToCreateResult(await handler.Handle(
            new CreateSupportRequestCommand(request),
            cancellationToken));

    /// <summary>
    /// Возвращает своё обращение (активное или закрытое) с лентой сообщений.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpGet("requests/{requestId:guid}")]
    public async Task<ActionResult<SupportRequestDetailResponse>> GetById(
        Guid requestId,
        [FromServices] IQueryHandler<
            SupportRequestDetailResponse,
            GetSupportRequestQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetSupportRequestQuery(requestId),
            cancellationToken));

    /// <summary>
    /// Отправляет сообщение в своё обращение: <c>201</c> для нового, <c>200</c> для повтора по
    /// <c>clientMessageId</c>.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="request">Текст и ключ идемпотентности.</param>
    /// <param name="handler">Обработчик команды.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpPost("requests/{requestId:guid}/messages")]
    public async Task<ActionResult<SupportMessageResponse>> SendMessage(
        Guid requestId,
        [FromBody] SendSupportMessageRequest request,
        [FromServices] ICommandHandler<
            SupportMessageSendResult<SupportMessageResponse>,
            SendSupportMessageCommand> handler,
        CancellationToken cancellationToken)
        => ToSendMessageResult(await handler.Handle(
            new SendSupportMessageCommand(requestId, request),
            cancellationToken));

    /// <summary>
    /// Отмечает своё обращение прочитанным клиентом; <c>204</c>.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="handler">Обработчик команды.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpPost("requests/{requestId:guid}/read")]
    public async Task<ActionResult> MarkRead(
        Guid requestId,
        [FromServices] ICommandHandler<MarkSupportRequestReadCommand> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new MarkSupportRequestReadCommand(requestId),
            cancellationToken));

    /// <summary>
    /// Возвращает число непрочитанных сообщений поддержки для бейджа кабинета.
    /// </summary>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpGet("unread-count")]
    public async Task<ActionResult<SupportUnreadCountResponse>> GetUnreadCount(
        [FromServices] IQueryHandler<
            SupportUnreadCountResponse,
            GetSupportUnreadCountQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetSupportUnreadCountQuery(),
            cancellationToken));
}
