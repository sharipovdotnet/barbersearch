namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Окно дат над лентой выбранного дня: до четырнадцати карточек в пределах календаря.
/// </summary>
/// <remarks>
/// <para>
/// Полоса всегда начинается сегодня, пока выбранная дата в неё помещается. Календарь умеет
/// выбрать дату дальше четырнадцати дней, поэтому для такой даты окно сдвигается: выбранный
/// день встаёт примерно третьим. Сдвиг не уходит в прошлое и не заходит за верхнюю границу
/// календаря (<see cref="CalendarHorizonDays"/>): у самой границы окно просто короче, чтобы
/// на полосе не было карточек, которые нельзя выбрать.
/// </para>
/// <para>
/// Построение чистое: оно ничего не запрашивает и не хранит состояние. Раздел «Записи»
/// только выставляет отметки выбранного дня и наличия записей на готовых карточках.
/// </para>
/// </remarks>
public static class BookingDateStrip
{
    /// <summary>
    /// Сколько карточек вмещает полоса: у верхней границы календаря их может быть меньше.
    /// </summary>
    public const int Days = 14;

    /// <summary>
    /// Дальний край календаря: сегодня плюс девяносто дней включительно.
    /// </summary>
    public const int CalendarHorizonDays = 90;

    /// <summary>
    /// Позиция выбранной даты в сдвинутой полосе: третья карточка.
    /// </summary>
    public const int SelectedPosition = 2;

    /// <summary>
    /// Держит дату в пределах календаря: от сегодняшней и не дальше горизонта.
    /// </summary>
    /// <param name="today">Сегодняшняя календарная дата устройства.</param>
    /// <param name="selected">Выбранная дата.</param>
    /// <returns>Дата внутри разрешённого окна.</returns>
    public static DateOnly ClampSelected(DateOnly today, DateOnly selected)
    {
        if (selected < today)
        {
            return today;
        }

        var maximum = today.AddDays(CalendarHorizonDays);

        return selected > maximum ? maximum : selected;
    }

    /// <summary>
    /// Первая дата окна для выбранного дня.
    /// </summary>
    /// <param name="today">Сегодняшняя календарная дата устройства.</param>
    /// <param name="selected">Выбранная дата.</param>
    /// <returns>Первая дата окна.</returns>
    public static DateOnly WindowStart(DateOnly today, DateOnly selected)
    {
        var day = ClampSelected(today, selected);

        if (day <= today.AddDays(Days - 1))
        {
            return today;
        }

        var start = day.AddDays(-SelectedPosition);

        return start < today ? today : start;
    }

    /// <summary>
    /// Строит карточки окна для выбранного дня.
    /// </summary>
    /// <param name="today">Сегодняшняя календарная дата устройства.</param>
    /// <param name="selected">Выбранная дата.</param>
    /// <returns>До четырнадцати карточек, выбранная отмечена.</returns>
    public static IReadOnlyList<BookingDateOption> Build(DateOnly today, DateOnly selected)
    {
        var day = ClampSelected(today, selected);
        var start = WindowStart(today, day);
        var maximum = today.AddDays(CalendarHorizonDays);
        var options = new List<BookingDateOption>(Days);

        for (var offset = 0; offset < Days; offset++)
        {
            var date = start.AddDays(offset);

            if (date > maximum)
            {
                break;
            }

            options.Add(new BookingDateOption(date, date == day));
        }

        return options;
    }
}
