using BarberSearch.Contracts.Users.Favorites;

namespace BarberSearch.Mobile.Core.Api.Favorites;

/// <summary>
/// Избранные мастера текущего пользователя: чтение списка и две записи.
/// </summary>
/// <remarks>
/// <para>
/// Ходит через клиент с <c>AuthenticatedHttpHandler</c>: список всегда принадлежит владельцу
/// токена, поэтому у чтения нет параметров, а у записей нет <c>X-CSRF-TOKEN</c> — antiforgery-фильтр
/// пропускает bearer-запрос (как у брони и заявки на роль мастера).
/// </para>
/// <para>
/// Запись принимает <c>userId</c>, потому что маршрут сервера —
/// <c>api/v1/users/{userId}/favorites/{barberProfileId}</c>. Свой идентификатор экран уже знает
/// из <c>GET api/v1/auth/me</c>: в токене его нет, и разбирать JWT ради этого не нужно.
/// </para>
/// </remarks>
public interface IFavoritesApi
{
    /// <summary>
    /// Читает избранное текущего пользователя.
    /// </summary>
    /// <remarks>
    /// Пагинации нет: сервер отдаёт список целиком, свежими сверху. Пустой массив — законный
    /// ответ, а не ошибка; <c>401</c> означает, что пары больше нет.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Избранные мастера в порядке сервера.</returns>
    /// <exception cref="BarberSearchApiException">API ответил ошибкой.</exception>
    Task<MyFavoritesResponse> GetFavoritesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Добавляет мастера в избранное пользователя.
    /// </summary>
    /// <remarks>
    /// Успех — <c>204</c> без тела. Повтор отвечает <c>409 user.addFavorite.duplicate</c>,
    /// а собственный профиль — <c>400 user.addFavorite.self</c>; оба разбирает экран.
    /// </remarks>
    /// <param name="userId">Пользователь; свой собственный.</param>
    /// <param name="barberProfileId">Профиль мастера.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <exception cref="BarberSearchApiException">API ответил ошибкой.</exception>
    Task AddFavoriteAsync(
        Guid userId,
        Guid barberProfileId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Убирает мастера из избранного пользователя.
    /// </summary>
    /// <remarks>
    /// Успех — <c>204</c> без тела. Если мастера там не было, сервер отвечает
    /// <c>404 user.removeFavorite.notFound</c>; экран считает это тем же результатом.
    /// </remarks>
    /// <param name="userId">Пользователь; свой собственный.</param>
    /// <param name="barberProfileId">Профиль мастера.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <exception cref="BarberSearchApiException">API ответил ошибкой.</exception>
    Task RemoveFavoriteAsync(
        Guid userId,
        Guid barberProfileId,
        CancellationToken cancellationToken = default);
}
