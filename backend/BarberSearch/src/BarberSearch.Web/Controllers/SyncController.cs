using Asp.Versioning;
using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Sync;
using BarberSearch.Application.Sync.GetSyncBookings;
using BarberSearch.Application.Sync.GetSyncFavorites;
using BarberSearch.Application.Sync.GetSyncProfile;
using BarberSearch.Application.Sync.GetSyncReviews;
using BarberSearch.Application.Sync.GetSyncSupport;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.Sync;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Web.Common;
using BarberSearch.Web.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BarberSearch.Web.Controllers;

/// <summary>
/// Delta-синхронизация пользовательских данных: пять ресурсов по <c>updatedAt</c>
/// и tombstone-удалениям, с непрозрачными курсорами и keyset-пагинацией.
/// </summary>
/// <remarks>
/// <para>
/// Эндпоинт один контроллер с пятью явными GET-действиями. Он только читает: CSRF-заголовок
/// не нужен, cookie-клиент тоже может читать. Владелец берётся из claim'а <c>sub</c>
/// (<c>ICurrentUser.RequireUserId()</c>), параметра <c>userId</c> нет: администратор здесь
/// не получает чужую delta, для админки есть отдельные онлайн-эндпоинты. Аноним получает
/// <c>401</c> через <c>[Authorize]</c>.
/// </para>
/// <para>
/// <c>cursor</c> необязателен: без него — полная синхронизация только живых строк,
/// с ним — инкремент живых строк и tombstone. <c>limit</c> — по умолчанию 100, допустимо
/// <c>1..200</c> (<c>400 sync.limit.invalid</c>). Битый курсор — <c>400 sync.cursor.invalid</c>,
/// чужой владелец/ресурс/эпоха или неизвестная версия — <c>409 sync.cursor.reset</c> без данных.
/// Неизвестный маршрут даёт <c>404</c>. Отдельной rate-limit-политики нет: действует
/// существующее ограничение аутентифицированных чтений.
/// </para>
/// </remarks>
[ApiController]
[Route("api/v{version:apiVersion}/sync")]
[ApiVersion(ApiVersions.V1)]
[Authorize]
public class SyncController : ApiController
{
    /// <summary>
    /// Delta броней пользователя — все статусы, удалений нет.
    /// </summary>
    /// <param name="cursor">Непрозрачный курсор продолжения; без него — полная синхронизация.</param>
    /// <param name="limit">Размер страницы: по умолчанию 100, допустимо 1..200.</param>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpGet("bookings")]
    public async Task<ActionResult<SyncPageResponse<BookingResponse>>> GetBookings(
        [FromQuery] string? cursor,
        [FromQuery] int? limit,
        [FromServices] IQueryHandler<SyncPageResponse<BookingResponse>, GetSyncBookingsQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetSyncBookingsQuery(cursor, limit),
            cancellationToken));

    /// <summary>
    /// Delta избранного: живые строки и tombstone-удаления.
    /// </summary>
    /// <param name="cursor">Непрозрачный курсор продолжения; без него — полная синхронизация.</param>
    /// <param name="limit">Размер страницы: по умолчанию 100, допустимо 1..200.</param>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpGet("favorites")]
    public async Task<ActionResult<SyncPageResponse<FavoriteBarberResponse>>> GetFavorites(
        [FromQuery] string? cursor,
        [FromQuery] int? limit,
        [FromServices] IQueryHandler<SyncPageResponse<FavoriteBarberResponse>, GetSyncFavoritesQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetSyncFavoritesQuery(cursor, limit),
            cancellationToken));

    /// <summary>
    /// Delta своих отзывов: живые строки и tombstone-удаления.
    /// </summary>
    /// <param name="cursor">Непрозрачный курсор продолжения; без него — полная синхронизация.</param>
    /// <param name="limit">Размер страницы: по умолчанию 100, допустимо 1..200.</param>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpGet("reviews")]
    public async Task<ActionResult<SyncPageResponse<MyReviewResponse>>> GetReviews(
        [FromQuery] string? cursor,
        [FromQuery] int? limit,
        [FromServices] IQueryHandler<SyncPageResponse<MyReviewResponse>, GetSyncReviewsQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetSyncReviewsQuery(cursor, limit),
            cancellationToken));

    /// <summary>
    /// Delta профиля текущего пользователя — не больше одной строки, с версией <c>updatedAt</c>.
    /// </summary>
    /// <param name="cursor">Непрозрачный курсор продолжения; без него — полная синхронизация.</param>
    /// <param name="limit">Размер страницы: по умолчанию 100, допустимо 1..200.</param>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpGet("profile")]
    public async Task<ActionResult<SyncPageResponse<MyProfileResponse>>> GetProfile(
        [FromQuery] string? cursor,
        [FromQuery] int? limit,
        [FromServices] IQueryHandler<SyncPageResponse<MyProfileResponse>, GetSyncProfileQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetSyncProfileQuery(cursor, limit),
            cancellationToken));

    /// <summary>
    /// Delta обращений в поддержку с полной лентой сообщений.
    /// </summary>
    /// <param name="cursor">Непрозрачный курсор продолжения; без него — полная синхронизация.</param>
    /// <param name="limit">Размер страницы: по умолчанию 100, допустимо 1..200.</param>
    /// <param name="handler">Обработчик запроса.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [HttpGet("support")]
    public async Task<ActionResult<SyncPageResponse<SupportRequestDetailResponse>>> GetSupport(
        [FromQuery] string? cursor,
        [FromQuery] int? limit,
        [FromServices] IQueryHandler<SyncPageResponse<SupportRequestDetailResponse>, GetSyncSupportQuery> handler,
        CancellationToken cancellationToken)
        => ToActionResult(await handler.Handle(
            new GetSyncSupportQuery(cursor, limit),
            cancellationToken));
}
