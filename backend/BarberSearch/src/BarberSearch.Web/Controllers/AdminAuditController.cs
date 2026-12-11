using Asp.Versioning;
using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Audit.Admin.GetAdminAuditLog;
using BarberSearch.Contracts.Audit.Admin;
using BarberSearch.Contracts.Common;
using BarberSearch.Web.Auth;
using BarberSearch.Web.Common;
using BarberSearch.Web.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BarberSearch.Web.Controllers;

/// <summary>
/// Журнал изменений: read-only лента аудита для администратора.
/// </summary>
/// <remarks>
/// <para>
/// Журнал неизменяем: здесь есть только <c>GET</c>, и <c>POST</c>/<c>PUT</c>/<c>DELETE</c>
/// не появятся — «отменить изменение» или «очистить журнал» противоречат смыслу аудита.
/// Записи пишет сервер при сохранении изменений, а не клиент.
/// </para>
/// <para>
/// В журнал попадают девять типов: <c>User</c>, <c>BarberProfile</c>, <c>PortfolioPhoto</c>,
/// <c>BarberService</c>, <c>Review</c>, <c>Salon</c>, <c>HairService</c>,
/// <c>Specialization</c> и <c>Booking</c> — allowlist <c>AuditTrail</c>. У брони пишутся
/// только изменения статуса, заметки барбера и времени визита: создание брони не
/// аудируется сознательно (бронь уже хранит владельца, время и цену, а строка на каждую
/// бронь раздувает журнал без новой информации). <c>PortfolioPhoto</c> и
/// <c>BarberService</c> — дети профиля, но отдельные типы: у кадра это жизненный цикл
/// контента, у услуги — прайс. Салоны, расписание и отпуска <c>BarberProfile</c> в allowlist
/// не входят.
/// </para>
/// <para>
/// Имя сущности не резолвится: запись хранит <c>entity_type</c> и <c>entity_id</c>, а имя
/// могло быть переименовано или удалено — «актуальное» имя рядом с историческим diff'ом
/// вводило бы в заблуждение. Порядок — свежие сверху, страницы — keyset по
/// <c>(occurred_at, id)</c>.
/// </para>
/// </remarks>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/v{version:apiVersion}/admin/audit")]
[ApiVersion(ApiVersions.V1)]
public class AdminAuditController : ApiController
{
    /// <summary>
    /// Возвращает страницу журнала с фильтрами типа сущности, автора и периода.
    /// </summary>
    /// <param name="entityType">Тип сущности: <c>all</c> (по умолчанию), <c>user</c>,
    /// <c>barber_profile</c>, <c>portfolio_photo</c>, <c>barber_service</c>, <c>review</c>,
    /// <c>salon</c>, <c>hair_service</c>, <c>specialization</c> или <c>booking</c>.</param>
    /// <param name="actor">Подстрока email автора; пустое значение — без фильтра.</param>
    /// <param name="from">Начальная дата UTC-суток включительно в формате <c>yyyy-MM-dd</c>.</param>
    /// <param name="to">Последняя дата UTC-суток включительно в формате <c>yyyy-MM-dd</c>.</param>
    /// <param name="cursor">Непрозрачный курсор следующей страницы.</param>
    /// <param name="pageSize">Размер страницы; по умолчанию 20, максимум 100.</param>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpGet]
    public async Task<ActionResult<PagedResponse<AdminAuditEntryResponse>>> Get(
        [FromQuery] string? entityType,
        [FromQuery] string? actor,
        [FromQuery] string? from,
        [FromQuery] string? to,
        [FromQuery] string? cursor,
        [FromQuery] int? pageSize,
        [FromServices] IQueryHandler<PagedResponse<AdminAuditEntryResponse>, GetAdminAuditLogQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetAdminAuditLogQuery(entityType, actor, from, to, cursor, pageSize),
            cancellationToken));
}
