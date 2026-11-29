using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.Users.Favorites;

namespace BarberSearch.Application.Users.GetMyFavorites;

/// <summary>
/// Запрос избранных барберов текущего пользователя.
/// </summary>
/// <remarks>
/// Параметра <c>userId</c> нет намеренно: список всегда принадлежит вызывающему, иначе
/// клиент мог бы прочитать чужое избранное, подставив идентификатор. Идентификатор берётся
/// из claim'а <c>sub</c> в обработчике.
/// </remarks>
public record GetMyFavoritesQuery : IQuery<MyFavoritesResponse>;
