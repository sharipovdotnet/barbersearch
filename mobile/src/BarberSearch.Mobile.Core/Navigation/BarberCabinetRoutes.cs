namespace BarberSearch.Mobile.Core.Navigation;

/// <summary>
/// Маршруты Shell для кабинета мастера.
/// </summary>
/// <remarks>
/// <para>
/// Строки собраны в одном месте по тому же правилу, что <see cref="AdminRoutes"/>: их знают
/// двое — страница, которая регистрируется, и раздел кабинета, который по ним переходит.
/// Веб держит свои адреса в <c>frontend/src/lib/barber-cabinet-path.ts</c>; телефон открывает
/// страницы Shell, поэтому адреса — короткие имена маршрутов, а не пути браузера.
/// </para>
/// <para>
/// Кабинет — один экран с четырьмя разделами (записи, расписание, салоны, профиль), а не
/// четыре вкладки: роль мастера редкая, и пятая вкладка нижней полосы занимала бы место
/// у всех остальных. Поэтому разделы переключаются внутри страницы кабинета, и маршрут
/// у кабинета один. Отдельные маршруты есть только у экранов, которые открываются поверх
/// кабинета: форма записи, перенос, заметка, онбординг, уведомления, статистика, правка
/// профиля, услуги, создание салона, добавление салона из публичного каталога, правка данных
/// салона, его состав и часы работы.
/// </para>
/// </remarks>
public static class BarberCabinetRoutes
{
    /// <summary>
    /// Кабинет мастера: четыре раздела и шапка с колокольчиком.
    /// </summary>
    public const string Cabinet = "barber-cabinet";

    /// <summary>
    /// Создание записи клиента вручную.
    /// </summary>
    public const string CreateBooking = "barber-booking-create";

    /// <summary>
    /// Перенос визита клиента.
    /// </summary>
    public const string RescheduleBooking = "barber-booking-reschedule";

    /// <summary>
    /// Заметка мастера к визиту.
    /// </summary>
    public const string BookingNote = "barber-booking-note";

    /// <summary>
    /// Создание профиля мастера и первого салона.
    /// </summary>
    public const string Onboarding = "barber-onboarding";

    /// <summary>
    /// Инбокс уведомлений мастера.
    /// </summary>
    public const string Notifications = "barber-notifications";

    /// <summary>
    /// Статистика мастера: страница поверх кабинета, вход — иконка в шапке.
    /// </summary>
    /// <remarks>
    /// Кабинет остаётся четырёхсекционным: статистика не становится пятым сегментом, а
    /// открывается значком рядом с колокольчиком и живёт отдельной страницей, как инбокс
    /// уведомлений. На 320 pt пятая равная доля не оставила бы ни подписи, ни тап-цели
    /// 44 pt, а возврат оставляет кабинет и выбранный раздел на месте.
    /// </remarks>
    public const string Statistics = "barber-statistics";

    /// <summary>
    /// Правка публичной карточки мастера.
    /// </summary>
    public const string EditProfile = "barber-profile-edit";

    /// <summary>
    /// Прайс: добавление услуги или правка цены и длительности.
    /// </summary>
    public const string ServiceEditor = "barber-service-editor";

    /// <summary>
    /// Создание собственного места приёма: страница поверх кабинета, а не модальное окно веба.
    /// </summary>
    public const string CreateSalon = "barber-salon-create";

    /// <summary>
    /// Добавление существующего салона из публичного каталога: отдельная страница поверх
    /// кабинета, чтобы поиск и выбор не делили экран с рабочим списком раздела.
    /// </summary>
    public const string AddSalon = "barber-salon-add";

    /// <summary>
    /// Правка данных салона владельцем: адрес, пояс и контакты.
    /// </summary>
    /// <remarks>
    /// В вебе это две кнопки («Изменить адрес» и «Изменить контакты») и один диалог с двумя
    /// независимыми <c>PUT</c>. На телефоне диалогов нет, а делить один экран на два
    /// означало бы две кнопки, два возврата и два баннера ради полей одной формы: правка
    /// данных — одна страница, которая отправляет те же два запроса по порядку.
    /// </remarks>
    public const string EditSalon = "barber-salon-edit";

    /// <summary>
    /// Часы работы салона: недельный график владельца отдельной страницей.
    /// </summary>
    /// <remarks>
    /// В вебе это диалог <c>SalonHoursDialog</c> с кнопкой «Часы работы» в карточке салона;
    /// на телефоне — страница поверх кабинета, как остальные дочерние экраны: возврат
    /// оставляет раздел «Салоны» на месте, а кнопка сохранения закреплена внизу и всегда
    /// видна. Секция часов на правке данных остаётся: форма вынесена в общий
    /// <c>SalonHoursSectionView</c> и переиспользуется обеими страницами.
    /// </remarks>
    public const string SalonHours = "barber-salon-hours";

    /// <summary>
    /// Состав салона: прикреплённые мастера, поиск кандидатов и открепление.
    /// </summary>
    /// <remarks>
    /// В вебе это диалог <c>SalonBarbersDialog</c>; на телефоне — страница поверх кабинета,
    /// как остальные дочерние экраны: возврат оставляет раздел «Салоны» на месте.
    /// </remarks>
    public const string SalonBarbers = "barber-salon-barbers";

    /// <summary>
    /// Переход ведёт на сам кабинет, а не на страницу поверх него.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Нужно странице кабинета: Shell поднимает <c>Navigated</c> и для перехода, который
    /// открыл сам кабинет. Погасить страницу на нём нельзя — её таймеры (тихое обновление
    /// «Записей» и счётчик непрочитанных) тогда не запустятся до первого возврата с
    /// дочернего экрана, и лента дня перестанет перечитываться сама.
    /// </para>
    /// <para>
    /// Место страницы в стеке учитывается: кабинет открывается поверх «Профиля» и в
    /// состоянии Shell выглядит как <c>//profile/barber-cabinet</c>, а дочерний экран —
    /// как <c>//profile/barber-cabinet/barber-booking-note</c>. Поэтому сравнивается
    /// последний сегмент, а не вся строка: один и тот же кабинет может быть открыт и
    /// относительно («barber-cabinet»), и абсолютно.
    /// </para>
    /// </remarks>
    /// <param name="location">Адрес из состояния навигации Shell; <c>null</c> — адреса нет.</param>
    /// <returns><c>true</c>, если адрес указывает на кабинет.</returns>
    public static bool IsCabinetLocation(string? location)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            return false;
        }

        var path = location.Trim().TrimEnd('/');

        return path.Equals(Cabinet, StringComparison.Ordinal)
            || path.EndsWith("/" + Cabinet, StringComparison.Ordinal);
    }
}
