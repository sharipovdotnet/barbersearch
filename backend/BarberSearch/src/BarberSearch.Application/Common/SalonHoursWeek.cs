using BarberSearch.Domain;
using BarberSearch.Domain.Salons;
using BarberSearch.Domain.WorkingSchedules;

namespace BarberSearch.Application.Common;

/// <summary>
/// Полная неделя часов салона: одно место, где решается, задана ли рамка.
/// </summary>
/// <remarks>
/// <para>
/// Решение #1: рамкой считается только ровно семь строк с семью разными днями недели.
/// Ноль строк — «не задано»; любое другое количество или повтор дня — повреждённые данные,
/// которые читаются как «не задано»: слоты из-за дырки в справочнике не блокируются.
/// </para>
/// <para>
/// Предикат общий для всех читателей — <see cref="SalonHoursGuard"/>, чтения расписания
/// мастера и чтения часов салона. Иначе <c>GET api/barber-profiles/{id}/schedule</c>
/// отдавал бы обрезанную рамку, пока остальные точки считают набор не заданным.
/// </para>
/// <para>
/// Неделя всегда упорядочена Monday..Sunday, у выходного дня время обнулено — ровно так
/// его хранит агрегат <see cref="Salon"/>.
/// </para>
/// </remarks>
public static class SalonHoursWeek
{
    private static readonly DayOfWeek[] WEEK_ORDER =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday
    ];

    /// <summary>
    /// Пробует прочитать полную неделю часов салона.
    /// </summary>
    /// <remarks>
    /// Возвращает <c>true</c> только для ровно семи строк с семью разными днями недели.
    /// Повтор дня или другое количество строк — повреждённые данные: результат <c>false</c>,
    /// <paramref name="week"/> пуст, ни одна точка чтения не ограничивает графики.
    /// </remarks>
    /// <param name="hours">Строки часов салона; порядок не важен.</param>
    /// <param name="week">
    /// Семь дней Monday..Sunday; пустой список, когда набор неполный или повреждён.
    /// </param>
    /// <returns><c>true</c>, если рамка задана полной неделей.</returns>
    public static bool TryGetWeek(
        IReadOnlyCollection<SalonWorkingHours> hours,
        out IReadOnlyList<WorkingDaySchedule> week)
    {
        ArgumentNullException.ThrowIfNull(hours);

        if (hours.Count != Constants.DAYS_IN_WEEK)
        {
            week = [];
            return false;
        }

        var hoursByDay = new Dictionary<DayOfWeek, SalonWorkingHours>(Constants.DAYS_IN_WEEK);

        foreach (var row in hours)
        {
            if (!hoursByDay.TryAdd(row.DayOfWeek, row))
            {
                // Семь строк, но день повторился: полной недели нет.
                week = [];
                return false;
            }
        }

        var days = new List<WorkingDaySchedule>(Constants.DAYS_IN_WEEK);

        foreach (var day in WEEK_ORDER)
        {
            if (!hoursByDay.TryGetValue(day, out var row))
            {
                week = [];
                return false;
            }

            days.Add(row.IsDayOff
                ? new WorkingDaySchedule(day, IsDayOff: true, TimeOnly.MinValue, TimeOnly.MinValue)
                : new WorkingDaySchedule(day, IsDayOff: false, row.StartTime, row.EndTime));
        }

        week = days;
        return true;
    }
}
