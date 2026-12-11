using Asp.Versioning;
using BarberSearch.Application.Abstractions;
using BarberSearch.Application.BarberProfiles.GetAdditionalServices;
using BarberSearch.Application.BarberProfiles.GetBarberProfile;
using BarberSearch.Application.BarberProfiles.GetBarberSlots;
using BarberSearch.Application.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Common;
using BarberSearch.Web.Common;
using BarberSearch.Web.Deployment;
using BarberSearch.Web.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace BarberSearch.Web.Controllers;

/// <summary>
/// Публичное чтение барберов: поиск, карточка и слоты.
/// </summary>
/// <remarks>
/// Все три действия открыты анонимно (<c>[AllowAnonymous]</c>): витрина «найти барбера
/// и записаться» должна работать без входа, иначе fallback-политика закрывает её целиком.
/// Вместо 401 злоупотребление ограничивает политика <c>reads</c> — 120 запросов в минуту
/// на адрес клиента (<c>Connection.RemoteIpAddress</c> после <c>UseForwardedHeaders</c>);
/// лишний запрос получает <c>429</c> с <c>Retry-After</c>. Ответы не содержат PII: поиск
/// отдаёт только активных и подтверждённых барберов, карточка — активные услуги и активные
/// салоны (неактивный или неподтверждённый профиль даёт 404), контактных данных
/// (email/телефон) в response-контрактах нет.
/// </remarks>
[ApiController]
[Route("api/v{version:apiVersion}/barbers")]
[ApiVersion(ApiVersions.V1)]
public class BarbersController : ApiController
{
    /// <summary>
    /// Ищет барберов с фильтрами и keyset-пагинацией.
    /// </summary>
    /// <remarks>
    /// Анонимное действие: 401 не возвращается, лимит — <c>reads</c> 120 запросов в минуту
    /// на адрес клиента. Отдаются только активные и подтверждённые профили.
    /// </remarks>
    /// <param name="city">Город салона. Пустая строка означает «без фильтра».</param>
    /// <param name="specializationId">Специализация. Пустой Guid означает «без фильтра».</param>
    /// <param name="hairServiceId">
    /// Услуга справочника (<c>hair_services.id</c>). Пустой Guid означает «без фильтра».
    /// Это не <c>barberServiceId</c> из брони (R-20).
    /// </param>
    /// <param name="date">Дата, на которую у барбера есть рабочий день.</param>
    /// <param name="time">
    /// Время начала визита в стенных часах салона: <c>HH:mm</c> или <c>HH:mm:ss</c>.
    /// Пустая строка означает «без фильтра», иной формат — <c>400</c> с кодом
    /// <c>barberSearch.time.invalid</c>. Работает вместе с <paramref name="date"/>: если
    /// время передано без даты, датой считается «сегодня» по часам сервера, потому что
    /// часового пояса клиента в контракте нет. Клиенты обычно передают оба параметра.
    /// </param>
    /// <param name="additionalService">
    /// Подстрока дополнительной услуги (регистронезависимая). Пустая строка означает
    /// «без фильтра»; совпадение ищется в любом элементе списка барбера.
    /// </param>
    /// <param name="cursor">Непрозрачный курсор следующей страницы из предыдущего ответа.</param>
    /// <param name="pageSize">Размер страницы; по умолчанию 20, максимум 100.</param>
    /// <param name="latitude">
    /// Широта клиента в градусах (<c>−90..90</c>) для сортировки «сначала ближайшие».
    /// Передаётся только вместе с <paramref name="longitude"/>: половина пары — <c>400</c>
    /// с кодом <c>barberSearch.location.invalid</c>.
    /// </param>
    /// <param name="longitude">
    /// Долгота клиента в градусах (<c>−180..180</c>); только вместе с
    /// <paramref name="latitude"/>.
    /// </param>
    /// <param name="salonType">
    /// Тип заведения именем enum (<c>Barbershop</c>, <c>hairdressingsalon</c>). Пустая строка
    /// означает «без фильтра», неизвестное значение — <c>400</c> с кодом
    /// <c>barberSearch.salonType.invalid</c>.
    /// </param>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitSettings.ReadsPolicyName)]
    [HttpGet]
    public async Task<ActionResult<PagedResponse<BarberSearchItemResponse>>> Search(
        [FromQuery] string? city,
        [FromQuery] Guid? specializationId,
        [FromQuery] Guid? hairServiceId,
        [FromQuery] DateOnly? date,
        [FromQuery] string? time,
        [FromQuery] string? additionalService,
        [FromQuery] string? cursor,
        [FromQuery] int? pageSize,
        [FromQuery] double? latitude,
        [FromQuery] double? longitude,
        [FromQuery] string? salonType,
        [FromServices] IQueryHandler<PagedResponse<BarberSearchItemResponse>, SearchBarbersQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new SearchBarbersQuery(
                city,
                specializationId,
                hairServiceId,
                date,
                time,
                cursor,
                pageSize,
                additionalService,
                latitude,
                longitude,
                salonType),
            cancellationToken));

    /// <summary>
    /// Возвращает подсказки фильтра «дополнительные услуги».
    /// </summary>
    /// <remarks>
    /// Анонимное действие с лимитом <c>reads</c> 120/мин на IP. Отдаются различные значения
    /// дополнительных услуг активных и подтверждённых профилей, до 100 строк, по алфавиту.
    /// Это подсказки свободного поля, а не справочник: фильтр поиска принимает подстроку,
    /// поэтому значение из ответа — лишь удобный пример, а не обязательный выбор.
    /// </remarks>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitSettings.ReadsPolicyName)]
    [HttpGet("additional-services")]
    public async Task<ActionResult<IReadOnlyList<string>>> GetAdditionalServices(
        [FromServices] IQueryHandler<IReadOnlyList<string>, GetAdditionalServicesQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetAdditionalServicesQuery(),
            cancellationToken));

    /// <summary>
    /// Возвращает карточку барбера: профиль, услуги, салоны, специализации и рейтинг.
    /// </summary>
    /// <remarks>
    /// Анонимное действие с лимитом <c>reads</c> 120/мин на IP. Карточка собирается только
    /// из публичных полей и активных услуг/салонов; для неактивного или неподтверждённого
    /// профиля — 404.
    /// </remarks>
    /// <param name="barberProfileId">Идентификатор профиля барбера.</param>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitSettings.ReadsPolicyName)]
    [HttpGet("{barberProfileId:guid}")]
    public async Task<ActionResult<BarberProfileResponse>> Get(
        Guid barberProfileId,
        [FromServices] IQueryHandler<BarberProfileResponse, GetBarberProfileQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetBarberProfileQuery(barberProfileId),
            cancellationToken));

    /// <summary>
    /// Возвращает свободные слоты барбера на дату.
    /// </summary>
    /// <remarks>
    /// Анонимное действие с лимитом <c>reads</c> 120/мин на IP: слоты — часть витрины,
    /// без них незалогиненный клиент не может выбрать время.
    /// День считается в часовом поясе салона: в ответе есть <c>timeZoneId</c> и границы дня
    /// в UTC. Без <paramref name="salonId"/> берётся основной активный салон; без
    /// <paramref name="hairServiceId"/> шаг сетки — <c>Constants.DEFAULT_SLOT_DURATION_MINUTES</c>
    /// (30 минут), иначе длительность услуги.
    /// <paramref name="hairServiceId"/> — услуга справочника; для брони в ответе есть
    /// <c>barberServiceId</c> той пары, по которой считалась длительность (R-20).
    /// </remarks>
    /// <param name="barberProfileId">Идентификатор профиля барбера.</param>
    /// <param name="date">Локальная дата салона.</param>
    /// <param name="hairServiceId">Идентификатор услуги справочника (<c>hair_services.id</c>).</param>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitSettings.ReadsPolicyName)]
    [HttpGet("{barberProfileId:guid}/slots")]
    public async Task<ActionResult<BarberSlotsResponse>> GetSlots(
        Guid barberProfileId,
        [FromQuery] DateOnly? date,
        [FromQuery] Guid? hairServiceId,
        [FromQuery] Guid? salonId,
        [FromServices] IQueryHandler<BarberSlotsResponse, GetBarberSlotsQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetBarberSlotsQuery(barberProfileId, date, hairServiceId, salonId),
            cancellationToken));
}
