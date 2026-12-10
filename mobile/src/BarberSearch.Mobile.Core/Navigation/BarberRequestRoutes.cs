namespace BarberSearch.Mobile.Core.Navigation;

/// <summary>
/// Маршруты Shell, связанные с заявкой клиента на роль мастера.
/// </summary>
/// <remarks>
/// <para>
/// Строки собраны в одном месте по тому же правилу, что <see cref="AdminRoutes"/>
/// и <see cref="BarberCabinetRoutes"/>: их знают двое — страница, которая на маршруте
/// <see cref="Request"/> регистрируется, и разбор push-уведомления, который решает, куда
/// вести нажатие. Разбор живёт в Core и не может читать константу страницы: иначе Core
/// ссылался бы на MAUI-страницы.
/// </para>
/// <para>
/// <see cref="Profile"/> — не экран заявки, а вкладка. Одобрение меняет роль клиента,
/// поэтому приложение просит войти заново, а кабинет мастера живёт в «Профиле».
/// </para>
/// </remarks>
public static class BarberRequestRoutes
{
    /// <summary>
    /// Экран заявки на роль мастера: форма, статус и причина отказа.
    /// </summary>
    public const string Request = "barber-request";

    /// <summary>
    /// Вкладка «Профиль».
    /// </summary>
    /// <remarks>
    /// Абсолютный маршрут Shell (<c>//</c>) переключает вкладку, а не кладёт страницу поверх
    /// текущей: после возврата из уведомления человек остаётся в обычном приложении.
    /// </remarks>
    public const string Profile = "//profile";
}
