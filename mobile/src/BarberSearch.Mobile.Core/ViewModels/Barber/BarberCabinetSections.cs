namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Индексы разделов кабинета мастера в порядке нижней панели вкладок.
/// </summary>
/// <remarks>
/// Порядок задаёт единый список разделов: «Главная», «Записи», «Статистика», «Расписание»,
/// «Салоны» и «Профиль». Вкладки нижней панели строятся из того же порядка, а дочерние
/// экраны просят раздел по индексу, поэтому менять его в одном месте нельзя.
/// </remarks>
public static class BarberCabinetSections
{
    /// <summary>«Главная»: сводка дня и быстрые действия.</summary>
    public const int Home = 0;

    /// <summary>«Записи»: список визитов клиентов.</summary>
    public const int Bookings = 1;

    /// <summary>«Статистика»: сводка заработка и работы мастера за период.</summary>
    public const int Statistics = 2;

    /// <summary>«Расписание»: недельная сетка приёма.</summary>
    public const int Schedule = 3;

    /// <summary>«Салоны»: места работы мастера.</summary>
    public const int Salons = 4;

    /// <summary>«Профиль»: публичная карточка и услуги.</summary>
    public const int Profile = 5;

    /// <summary>Число разделов кабинета.</summary>
    public const int Count = 6;
}
