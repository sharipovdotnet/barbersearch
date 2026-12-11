using Asp.Versioning;
using BarberSearch.Application.Abstractions;
using BarberSearch.Application.BarberStatistics.GetBarberStatistics;
using BarberSearch.Contracts.BarberStatistics;
using BarberSearch.Web.Auth;
using BarberSearch.Web.Common;
using BarberSearch.Web.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BarberSearch.Web.Controllers;

/// <summary>
/// Статистика мастера за период: агрегатный срез для экрана «Статистика» кабинета барбера.
/// </summary>
/// <remarks>
/// <para>
/// Раздел только для роли <c>Barber</c>: <c>BarberOnly</c> на контроллере, аноним получает
/// <c>401</c>, клиент и администратор — <c>403</c> от auth-middleware. Профиль мастера берётся
/// из claim'а <c>barber_profile_id</c> (см. <c>ICurrentUser.TryGetBarberProfileId</c>):
/// идентификатора профиля нет ни в пути, ни в query, поэтому запросить чужую статистику нечем.
/// Роль без привязанного профиля получает <c>403 auth.forbidden</c> от обработчика.
/// </para>
/// <para>
/// Период приходит строками <c>yyyy-MM-dd</c> и разбирается в обработчике, чтобы кривой формат,
/// отсутствующая дата, обратный порядок и период длиннее 366 дней отвечали одним кодом
/// <c>barber.statistics.period</c> (<c>400</c>). Дни периода — локальные календарные дни салона,
/// а не UTC-сутки. <c>salonId</c> зарезервирован для фильтра по салону: обработчик проверяет,
/// что салон принадлежит мастеру, иначе <c>400 barber.statistics.salon</c>. Ответ — <c>200</c>,
/// <c>401</c> без входа, <c>403</c> без роли, <c>429</c> по лимиту и <c>500</c>; <c>404</c>
/// у статистики нет.
/// </para>
/// <para>
/// Только чтение: ни мутаций, ни записей в журнал изменений, ни кэша на сервере. Общего
/// middleware с <c>no-store</c> нет — заголовок выставляет само действие атрибутом
/// <see cref="ResponseCacheAttribute"/> (<c>no-store,no-cache</c> на любом результате действия,
/// включая контрактный <c>400</c>).
/// </para>
/// </remarks>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.BarberOnly)]
[Route("api/v{version:apiVersion}/barber/statistics")]
[ApiVersion(ApiVersions.V1)]
public class BarberStatisticsController : ApiController
{
    /// <summary>
    /// Возвращает типизированные секции статистики мастера за включительный период.
    /// </summary>
    /// <param name="from">Первый локальный день периода, <c>yyyy-MM-dd</c>.</param>
    /// <param name="to">Последний локальный день периода, <c>yyyy-MM-dd</c>.</param>
    /// <param name="compare">Сравнивать ли с предыдущим периодом той же длины.</param>
    /// <param name="salonId">Необязательный салон мастера; сужает агрегаты по броням.</param>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<BarberStatisticsResponse>> Get(
        [FromQuery] string? from,
        [FromQuery] string? to,
        [FromQuery] bool compare,
        [FromQuery] string? salonId,
        [FromServices] IQueryHandler<BarberStatisticsResponse, GetBarberStatisticsQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetBarberStatisticsQuery(from, to, compare, salonId),
            cancellationToken));
}
