using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Users;

namespace BarberSearch.Mobile.Core.Navigation;

/// <summary>
/// Стартовые маршруты по роли пользователя и проверка, стоит ли Shell на корне вкладки.
/// </summary>
/// <remarks>
/// <para>
/// Мастер и администратор работают в приложении, а не ищут клиента: после запуска и входа им
/// нужен рабочий экран, а клиенту — «Поиск». Сами рабочие экраны — дочерние страницы
/// «Профиля» (<see cref="BarberCabinetRoutes.Cabinet"/> и <see cref="AdminRoutes.Hub"/>),
/// поэтому маршрут роли — абсолютный путь вкладки с сегментом страницы. Строки собраны здесь,
/// а не во ViewModel: их читают и планировщик старта в Core, и разметка Shell в MAUI-приложении.
/// </para>
/// <para>
/// <see cref="RouteFor(UserRole)"/> возвращает <c>null</c> для роли без рабочего экрана:
/// клиент остаётся на «Поиске», а незнакомая роль из будущей версии сервера не должна
/// отправлять человека на случайную страницу.
/// </para>
/// </remarks>
public static class RoleLandingRoutes
{
    /// <summary>
    /// Вкладка «Поиск»: стартовый экран клиента.
    /// </summary>
    public const string SearchTab = "//search";

    /// <summary>
    /// Вкладка «Профиль»: корень, на который открываются кабинет мастера и администрирование.
    /// </summary>
    public const string ProfileTab = "//profile";

    /// <summary>
    /// Возвращает стартовый маршрут для роли.
    /// </summary>
    /// <remarks>
    /// Мастер попадает в кабинет, администратор — в хаб администрирования; у остальных ролей
    /// стартового маршрута нет, и вызывающий оставляет вкладку по умолчанию.
    /// </remarks>
    /// <param name="role">Роль из профиля.</param>
    /// <returns>Абсолютный маршрут Shell либо <c>null</c>.</returns>
    public static string? RouteFor(UserRole role) => role switch
    {
        UserRole.Barber => ProfileTab + "/" + BarberCabinetRoutes.Cabinet,
        UserRole.Admin => ProfileTab + "/" + AdminRoutes.Hub,
        _ => null,
    };

    /// <summary>
    /// Возвращает стартовый маршрут по профилю.
    /// </summary>
    /// <remarks>
    /// Профиль может отсутствовать: тогда роль неизвестна и маршрута нет.
    /// </remarks>
    /// <param name="profile">Профиль из кэша или из <c>GET api/users/me</c> либо <c>null</c>.</param>
    /// <returns>Абсолютный маршрут Shell либо <c>null</c>.</returns>
    public static string? RouteFor(MyProfileResponse? profile) =>
        profile is null ? null : RouteFor(profile.Role);

    /// <summary>
    /// Проверяет, что адрес Shell — ровно корень указанной вкладки.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Сравнение нужно, чтобы не переходить на вкладку повторно и не путать её корень с
    /// дочерней страницей: приложение, открывшееся по роли, должно один раз перейти на
    /// вкладку и не дёргать навигацию на каждом изменении состояния Shell.
    /// </para>
    /// <para>
    /// Адрес состояния Shell различается ведущими и замыкающими слешами
    /// (<c>//profile</c>, <c>/profile</c>, <c>profile/</c>) и может нести строку запроса или
    /// фрагмент, поэтому оба значения нормализуются: пробелы по краям отбрасываются, всё
    /// начиная с <c>?</c> или <c>#</c> — тоже, затем снимаются слеши с обоих концов.
    /// Сравнение регистрозависимое: маршруты Shell регистрозависимы.
    /// </para>
    /// </remarks>
    /// <param name="location">Адрес из состояния навигации Shell; <c>null</c> — адреса нет.</param>
    /// <param name="tabRoute">Маршрут корня вкладки, например <see cref="ProfileTab"/>.</param>
    /// <returns><c>true</c>, если адрес указывает ровно на корень вкладки.</returns>
    public static bool IsAtTab(string? location, string tabRoute)
    {
        if (string.IsNullOrWhiteSpace(location) || string.IsNullOrWhiteSpace(tabRoute))
        {
            return false;
        }

        var path = StripQueryAndFragment(location.Trim()).Trim('/');
        var tab = StripQueryAndFragment(tabRoute.Trim()).Trim('/');

        return path.Length > 0
            && tab.Length > 0
            && string.Equals(path, tab, StringComparison.Ordinal);
    }

    /// <summary>
    /// Отбрасывает строку запроса и фрагмент: Shell может дописать их к месту страницы.
    /// </summary>
    /// <param name="value">Адрес без пробелов по краям.</param>
    /// <returns>Путь до первого <c>?</c> или <c>#</c>.</returns>
    private static string StripQueryAndFragment(string value)
    {
        var end = value.Length;

        var queryIndex = value.IndexOf('?');
        if (queryIndex >= 0)
        {
            end = Math.Min(end, queryIndex);
        }

        var fragmentIndex = value.IndexOf('#');
        if (fragmentIndex >= 0)
        {
            end = Math.Min(end, fragmentIndex);
        }

        return value[..end];
    }
}
