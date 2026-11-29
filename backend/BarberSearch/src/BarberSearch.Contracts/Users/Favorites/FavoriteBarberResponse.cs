using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;

namespace BarberSearch.Contracts.Users.Favorites;

/// <summary>
/// Строка списка избранных барберов текущего пользователя.
/// </summary>
/// <remarks>
/// Форма повторяет <c>BarberSearchItemResponse</c> там, где это возможно, чтобы клиент
/// переиспользовал свои объединения грейда и вида места. Это проекция, а не агрегат:
/// коллекции профиля (услуги, салоны, фото) в избранное не загружаются.
/// <see cref="Rating"/> = <c>null</c> означает «опубликованных отзывов ещё нет»;
/// <see cref="IsActive"/> = <c>false</c> — профиль выключен, но строка остаётся в списке:
/// решает клиент, что с ней делать.
/// </remarks>
/// <param name="BarberProfileId">Идентификатор профиля барбера.</param>
/// <param name="DisplayName">Отображаемое имя мастера.</param>
/// <param name="AvatarUrl">
/// Аватар владельца профиля либо <c>null</c>, если он не загружен, ещё не одобрен или
/// скрыт администратором. Маска та же, что в публичном поиске и карточке.
/// </param>
/// <param name="Grade">Грейд барбера; строка того же перечисления, что в <c>GET api/barbers</c>.</param>
/// <param name="Rating">Средний рейтинг в шкале 1.00..5.00 либо <c>null</c>, если отзывов нет.</param>
/// <param name="ReviewsCount">Количество опубликованных отзывов.</param>
/// <param name="IsVerified">Подтверждён ли профиль администратором.</param>
/// <param name="IsActive">
/// Включён ли профиль. Выключенные профили из списка не выбрасываются: избранное — это
/// закладки пользователя, а не витрина.
/// </param>
/// <param name="PrimarySalonName">Название основного активного салона либо <c>null</c>.</param>
/// <param name="City">Город основного активного салона либо <c>null</c>.</param>
/// <param name="PrimaryPlaceKind">
/// Вид места основного активного салона либо <c>null</c>; строка того же перечисления,
/// что в <c>GET api/barbers</c>.
/// </param>
/// <param name="AddedAt">Когда барбер добавлен в избранное; по нему список идёт свежими сверху.</param>
public record FavoriteBarberResponse(
    Guid BarberProfileId,
    string DisplayName,
    string? AvatarUrl,
    Grade Grade,
    decimal? Rating,
    int ReviewsCount,
    bool IsVerified,
    bool IsActive,
    string? PrimarySalonName,
    string? City,
    PlaceKind? PrimaryPlaceKind,
    DateTimeOffset AddedAt);
