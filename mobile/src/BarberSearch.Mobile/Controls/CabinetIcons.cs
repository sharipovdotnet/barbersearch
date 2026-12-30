namespace BarberSearch.Mobile.Controls;

/// <summary>
/// Контуры разделов, вкладок и действий кабинета мастера — те же lucide, что в навигации
/// кабинета на вебе (<c>frontend/src/components/barber/barber-cabinet-nav.tsx</c>), плюс знак
/// «Статистика» для нижней панели телефона и <c>life_buoy</c> для строки «Поддержка». У
/// вкладки «Ещё» контура в этом списке нет: её три точки рисует вариант <c>IsEllipsis</c>
/// вкладки <see cref="CabinetTab"/>.
/// </summary>
/// <remarks>
/// Строки — SVG-пути на холсте 24×24, собранные из фигур lucide: прямоугольники и круги
/// разложены в дуги, а все подпути начинаются абсолютным <c>M</c>, чтобы один <c>Path</c>
/// рисовал весь знак. Цвет сюда не входит: его задаёт состояние вкладки в
/// <see cref="CabinetTab"/>, поэтому знак перекрашивается вместе с темой и выбором.
/// </remarks>
internal static class CabinetIcons
{
    /// <summary>«Главная»: lucide <c>house</c>.</summary>
    public const string House =
        "M15 21v-8a1 1 0 0 0-1-1h-4a1 1 0 0 0-1 1v8 "
        + "M3 10a2 2 0 0 1 .709-1.528l7-5.999a2 2 0 0 1 2.582 0l7 5.999A2 2 0 0 1 21 10v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z";

    /// <summary>«Записи»: lucide <c>calendar-check</c>.</summary>
    public const string CalendarCheck =
        "M8 2v3 M16 2v3 M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z "
        + "M3 9h18 M9 15l2 2 4-4";

    /// <summary>«Статистика»: lucide <c>chart-no-axes-column</c>.</summary>
    public const string Chart = "M6 20V12 M12 20V4 M18 20V9";

    /// <summary>«Расписание»: lucide <c>calendar-clock</c>.</summary>
    public const string CalendarClock =
        "M16 2v3 M17 15.5v1.7l1 .625 "
        + "M21 8.936V5a2 2 0 0 0-2-2H5a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h3.935 "
        + "M3 9h9.873 M8 2v3 M22 17a5 5 0 1 1-10 0 5 5 0 0 1 10 0";

    /// <summary>«Салоны»: lucide <c>map-pin</c>.</summary>
    public const string MapPin =
        "M20 10c0 4.993-5.539 10.193-7.399 11.799a1 1 0 0 1-1.202 0"
        + "C9.539 20.193 4 14.993 4 10a8 8 0 0 1 16 0 "
        + "M15 10a3 3 0 1 1-6 0 3 3 0 0 1 6 0";

    /// <summary>«Профиль»: lucide <c>user-round</c>.</summary>
    public const string UserRound =
        "M17 8a5 5 0 1 1-10 0 5 5 0 0 1 10 0 M20 21a8 8 0 0 0-16 0";

    /// <summary>«Поддержка»: lucide <c>life-buoy</c> — тот же знак, что у карточки поддержки в хабе.</summary>
    public const string LifeBuoy =
        "M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0 "
        + "M16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0 "
        + "M4.93 4.93l4.24 4.24 M14.83 9.17l4.24-4.24 "
        + "M14.83 14.83l4.24 4.24 M9.17 14.83l-4.24 4.24";
}
