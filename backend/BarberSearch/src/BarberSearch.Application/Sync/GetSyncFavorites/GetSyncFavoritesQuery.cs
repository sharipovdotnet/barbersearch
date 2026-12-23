using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.Sync;
using BarberSearch.Contracts.Users.Favorites;

namespace BarberSearch.Application.Sync.GetSyncFavorites;

/// <summary>
/// Delta-запрос избранного текущего пользователя: живые строки и tombstone-удаления.
/// </summary>
/// <param name="Cursor">Курсор продолжения; <c>null</c> или пустая строка — полная синхронизация.</param>
/// <param name="Limit">Размер страницы; <c>null</c> — 100, допустимо 1..200.</param>
public sealed record GetSyncFavoritesQuery(string? Cursor, int? Limit)
    : IQuery<SyncPageResponse<FavoriteBarberResponse>>;
