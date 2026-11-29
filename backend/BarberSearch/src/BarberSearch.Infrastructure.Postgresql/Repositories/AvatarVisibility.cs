using System.Linq.Expressions;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Users;

namespace BarberSearch.Infrastructure.Postgresql.Repositories;

/// <summary>
/// Публичная видимость аватара: одно правило для всех чтений, отдающих фото в строке.
/// </summary>
/// <remarks>
/// <para>
/// Кадр публичен, только когда администратор его не скрыл (<see cref="User.IsAvatarBlocked"/> =
/// <c>false</c>) и он одобрен (<see cref="User.AvatarModerationStatus"/> =
/// <see cref="PhotoModerationStatus.Approved"/>). Предикат применяется в SQL: карточка
/// выбирает <c>avatar_url</c> только у публичного кадра, а избранное левым соединением
/// с публичными владельцами оставляет строку и подставляет <c>null</c>, поэтому скрытый
/// аватар не утекает и не выбрасывает барбера из списка.
/// </para>
/// <para>
/// Публичный поиск держит маску тернарником в своём наборном запросе
/// (<c>BuildSearchAvatarsQuery</c>): ему нужна пара «владелец — аватар» на страницу, и
/// <c>CASE</c> проверен отдельным тестом. Правило там то же; новые чтения берут его отсюда.
/// </para>
/// </remarks>
internal static class AvatarVisibility
{
    /// <summary>
    /// Предикат публичного кадра: не скрыт администратором и одобрен.
    /// </summary>
    internal static readonly Expression<Func<User, bool>> IsPublic =
        user => !user.IsAvatarBlocked
                && user.AvatarModerationStatus == PhotoModerationStatus.Approved;

    /// <summary>
    /// Оставляет в наборе только публичные аватары; скрытый или неодобренный кадр
    /// в набор не попадает.
    /// </summary>
    /// <param name="users">Исходный набор пользователей.</param>
    internal static IQueryable<User> WherePublic(IQueryable<User> users)
    {
        ArgumentNullException.ThrowIfNull(users);

        return users.Where(IsPublic);
    }
}
