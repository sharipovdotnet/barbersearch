namespace BarberSearch.Contracts.Users.Favorites;

/// <summary>
/// Избранные барберы текущего пользователя.
/// </summary>
/// <remarks>
/// Владелец списка всегда вызывающий: <c>GET api/users/me/favorites</c> не принимает
/// идентификатор пользователя и берёт его из claim'а <c>sub</c>. Pagination нет: избранное —
/// это закладки, и список отдаётся целиком, свежими сверху.
/// </remarks>
/// <param name="Items">
/// Элементы списка, отсортированные по <c>favorite_barbers.created_at</c> по убыванию;
/// пустой массив, если избранного нет.
/// </param>
public record MyFavoritesResponse(IReadOnlyList<FavoriteBarberResponse> Items);
