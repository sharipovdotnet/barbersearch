using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Domain;

namespace BarberSearch.Infrastructure.Postgresql.Repositories;

/// <summary>
/// Одна строка <c>salon_working_hours</c> в том виде, в котором её читают слоты
/// и проекция «Мои салоны»: день недели, выходной и вилка.
/// </summary>
internal sealed record SalonHoursRow(
    DayOfWeek DayOfWeek,
    bool IsDayOff,
    TimeOnly StartTime,
    TimeOnly EndTime);

/// <summary>
/// Чем закончилось применение рамки к окну дня мастера.
/// </summary>
/// <remarks>
/// Нужен репозиторию только для журнала: поведение целиком задают поля
/// <see cref="SalonHoursFrameResult"/>. Повреждённые данные (<see cref="Corrupted"/>)
/// и дырка в справочнике (<see cref="DayMissing"/>) не ограничивают слоты, но обязаны
/// оставить след в логе.
/// </remarks>
internal enum SalonHoursFrameOutcome
{
    /// <summary>Мастер в этот день и так не работает — рамка не применялась.</summary>
    NotWorkingDay,

    /// <summary>Часы салона не заданы (ноль строк) — окно мастера не менялось.</summary>
    NotConfigured,

    /// <summary>Строк не ноль и не семь — повреждённые данные, рамка не применялась.</summary>
    Corrupted,

    /// <summary>Строк семь, но нужного дня нет — рамка не применялась.</summary>
    DayMissing,

    /// <summary>Салон в этот день закрыт.</summary>
    DayOff,

    /// <summary>Окно мастера не пересекается с часами салона.</summary>
    NoOverlap,

    /// <summary>Окно мастера подрезано часами салона.</summary>
    Applied
}

/// <summary>
/// Итог применения часов салона к окну дня мастера.
/// </summary>
/// <param name="IsWorkingDay">Работает ли мастер в этот день после применения рамки.</param>
/// <param name="StartTime">Начало окна; меняется только при <see cref="SalonHoursFrameOutcome.Applied"/>.</param>
/// <param name="EndTime">Конец окна; меняется только при <see cref="SalonHoursFrameOutcome.Applied"/>.</param>
/// <param name="Outcome">Что именно сделала рамка.</param>
internal readonly record struct SalonHoursFrameResult(
    bool IsWorkingDay,
    TimeOnly StartTime,
    TimeOnly EndTime,
    SalonHoursFrameOutcome Outcome);

/// <summary>
/// Рамка часов салона над окном дня мастера: чистые функции, ни БД, ни логгера внутри.
/// </summary>
/// <remarks>
/// <para>
/// Рамка режется дважды (решение #2): на записи графика мастера отвечает
/// <c>SalonHoursGuard</c>, а здесь — чтение слотов. Второе важнее: оно закрывает уже
/// сохранённые графики и смену часов «вниз», когда мастер поставил «до 21:00», а салон
/// закрывается в 20:00.
/// </para>
/// <para>
/// Ноль строк — «не задано», окно мастера не меняется: салоны, жившие до среза, работают
/// ровно как раньше. Семь строк — рамка задана. Любое другое количество — повреждённые
/// данные: читаем как «не задано» (решение #1). Семь строк без нужного дня — тоже дырка
/// в справочнике: не блокируем слоты, но репозиторий пишет <c>LogError</c>.
/// </para>
/// <para>
/// Касание границ пересечением считается: визит, заканчивающийся ровно в закрытие, — норма.
/// Пустое пересечение (мастер работает только вне часов салона) — выходной.
/// </para>
/// </remarks>
internal static class SalonHoursFrame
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
    /// Применяет часы салона к окну дня мастера.
    /// </summary>
    /// <param name="dayOfWeek">День недели, который читается из рамки.</param>
    /// <param name="isWorkingDay">Работает ли мастер в этот день до применения рамки.</param>
    /// <param name="barberStart">Начало окна мастера (с учётом исключения на дату).</param>
    /// <param name="barberEnd">Конец окна мастера (с учётом исключения на дату).</param>
    /// <param name="salonHours">Все строки часов салона; порядок не важен.</param>
    /// <returns>
    /// Подрезанное окно и признак рабочего дня. Всё, кроме <see cref="SalonHoursFrameOutcome.Applied"/>,
    /// возвращает окно мастера без изменений.
    /// </returns>
    public static SalonHoursFrameResult Apply(
        DayOfWeek dayOfWeek,
        bool isWorkingDay,
        TimeOnly barberStart,
        TimeOnly barberEnd,
        SalonHoursRow[] salonHours)
    {
        ArgumentNullException.ThrowIfNull(salonHours);

        // Мастер в этот день и так не работает: сужать нечего.
        if (!isWorkingDay)
        {
            return new SalonHoursFrameResult(
                isWorkingDay,
                barberStart,
                barberEnd,
                SalonHoursFrameOutcome.NotWorkingDay);
        }

        // Ноль строк — «не задано»: обратная совместимость с салонами, жившими до среза.
        if (salonHours.Length == 0)
        {
            return new SalonHoursFrameResult(
                isWorkingDay,
                barberStart,
                barberEnd,
                SalonHoursFrameOutcome.NotConfigured);
        }

        // Рамка задана только полной неделей из семи строк. Другое количество — повреждённые
        // данные: решение #1 читает их как «не задано», слоты из-за справочника не роняем.
        if (salonHours.Length != Constants.DAYS_IN_WEEK)
        {
            return new SalonHoursFrameResult(
                isWorkingDay,
                barberStart,
                barberEnd,
                SalonHoursFrameOutcome.Corrupted);
        }

        var salonDay = salonHours.FirstOrDefault(row => row.DayOfWeek == dayOfWeek);

        // Семь строк, но нужного дня нет: не блокируем день из-за дырки в справочнике.
        if (salonDay is null)
        {
            return new SalonHoursFrameResult(
                isWorkingDay,
                barberStart,
                barberEnd,
                SalonHoursFrameOutcome.DayMissing);
        }

        if (salonDay.IsDayOff)
        {
            return new SalonHoursFrameResult(
                false,
                barberStart,
                barberEnd,
                SalonHoursFrameOutcome.DayOff);
        }

        var startTime = barberStart > salonDay.StartTime ? barberStart : salonDay.StartTime;
        var endTime = barberEnd < salonDay.EndTime ? barberEnd : salonDay.EndTime;

        // Пустое пересечение: мастер работает только вне часов салона — дня нет.
        // Равенство границ сюда не попадает: визит, кончающийся ровно в закрытие, — норма.
        if (endTime <= startTime)
        {
            return new SalonHoursFrameResult(
                false,
                barberStart,
                barberEnd,
                SalonHoursFrameOutcome.NoOverlap);
        }

        return new SalonHoursFrameResult(
            true,
            startTime,
            endTime,
            SalonHoursFrameOutcome.Applied);
    }

    /// <summary>
    /// Часы салона для контракта: семь дней в порядке Monday..Sunday.
    /// </summary>
    /// <remarks>
    /// <c>null</c> — часы не заданы или повреждены (не полная неделя из семи разных дней),
    /// это не то же самое, что пустой список. Правило то же, что у <see cref="Apply"/>:
    /// рамкой считается только полная неделя. Порядок строк в базе не гарантирован,
    /// поэтому дни раскладываются по <see cref="WEEK_ORDER"/>.
    /// </remarks>
    /// <param name="salonHours">Все строки часов салона; порядок не важен.</param>
    /// <returns>Семь дней Monday..Sunday либо <c>null</c>.</returns>
    public static List<BarberScheduleDayResponse>? ToScheduleDays(
        SalonHoursRow[] salonHours)
    {
        ArgumentNullException.ThrowIfNull(salonHours);

        var hoursByDay = salonHours
            .GroupBy(hours => hours.DayOfWeek)
            .ToDictionary(group => group.Key, group => group.First());

        if (salonHours.Length != Constants.DAYS_IN_WEEK
            || hoursByDay.Count != Constants.DAYS_IN_WEEK)
        {
            return null;
        }

        return WEEK_ORDER
            .Select(day =>
            {
                var hours = hoursByDay[day];
                return new BarberScheduleDayResponse(
                    day,
                    hours.IsDayOff,
                    hours.StartTime,
                    hours.EndTime);
            })
            .ToList();
    }
}
