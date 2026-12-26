namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Индексы разделов кабинета мастера в порядке нижней панели вкладок.
/// </summary>
/// <remarks>
/// Порядок обязан совпадать с массивом <c>_sections</c> в <c>BarberCabinetPage</c>:
/// вкладки строятся из того же массива, а дочерние экраны просят раздел по индексу.
/// </remarks>
public static class BarberCabinetSections
{
    /// <summary>«Главная»: сводка дня и быстрые действия.</summary>
    public const int Home = 0;

    /// <summary>«Записи»: список визитов клиентов.</summary>
    public const int Bookings = 1;

    /// <summary>«Расписание»: недельная сетка приёма.</summary>
    public const int Schedule = 2;

    /// <summary>«Салоны»: места работы мастера.</summary>
    public const int Salons = 3;

    /// <summary>«Профиль»: публичная карточка и услуги.</summary>
    public const int Profile = 4;

    /// <summary>Число разделов кабинета.</summary>
    public const int Count = 5;
}
