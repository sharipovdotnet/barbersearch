using System.Globalization;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain;
using BarberSearch.Domain.Salons;
using BarberSearch.Domain.WorkingSchedules;
using Shared;

namespace BarberSearch.Application.Common;

/// <summary>
/// Хранитель рамки часов салона: проверяет, что недельный график мастера помещается
/// в часы работы салона. Чистые функции — ни БД, ни <c>async</c>, ни логгера внутри.
/// </summary>
/// <remarks>
/// <para>
/// Рамка режется дважды: этот гард отвечает <c>409 barberSchedule.outsideSalonHours</c>
/// на запись графика, а чтение слотов дополнительно подрезает уже сохранённые графики.
/// Здесь только первая половина — без обращения к базе.
/// </para>
/// <para>
/// Строгость зависит от вида места: <see cref="PlaceKind.Salon"/> и
/// <see cref="PlaceKind.RentalStudio"/> — жёстко, <see cref="PlaceKind.SoloStudio"/>,
/// <see cref="PlaceKind.Home"/> и <see cref="PlaceKind.Mobile"/> — мягко: рамка только
/// режет слоты, сохранять график за ней можно.
/// </para>
/// <para>
/// Невалидный набор дней (ни один, ни семь дней, повтор дня или рабочий день с концом
/// не позже начала) гард не проверяет: такой запрос отклоняет домен своим <c>400</c>,
/// и подменять ошибку запроса конфликтом нельзя. Один день — это добавление одного дня
/// недели, семь — замена всей недели. Неполный набор часов салона — повреждённые данные:
/// ноль строк, шесть строк или повтор дня читаются как «не задано», ограничений нет.
/// </para>
/// <para>
/// Касание границ нарушением не считается: визит, заканчивающийся ровно в закрытие, — норма.
/// </para>
/// </remarks>
public static class SalonHoursGuard
{
    /// <summary>
    /// Проверяет график мастера против часов салона.
    /// </summary>
    /// <remarks>
    /// Нарушение — одна ошибка <c>409</c> с кодом
    /// <see cref="ApiErrorCodes.Schedule.OutsideSalonHours"/>; текст перечисляет дни
    /// и обе вилки времени. Дни возвращаются в порядке Monday..Sunday.
    /// </remarks>
    /// <param name="kind">Вид места приёма: задаёт жёсткость рамки.</param>
    /// <param name="days">
    /// Дни мастера: один день (добавление дня недели) или вся неделя (замена недели).
    /// </param>
    /// <param name="salonHours">
    /// Часы салона; любой набор, кроме ровно семи разных дней, — «не задано».
    /// </param>
    /// <returns><c>null</c>, если график допустим; иначе конфликт.</returns>
    public static Failure? Check(
        PlaceKind kind,
        IReadOnlyCollection<WorkingDaySchedule> days,
        IReadOnlyCollection<SalonWorkingHours> salonHours)
    {
        ArgumentNullException.ThrowIfNull(days);
        ArgumentNullException.ThrowIfNull(salonHours);

        // Рамка задана только полным набором из семи разных дней. Ноль строк — «не задано»,
        // другое количество или повтор дня — повреждённые данные, тоже «не задано»:
        // блокировать сохранение из-за дырки в справочнике нельзя.
        if (!SalonHoursWeek.TryGetWeek(salonHours, out var salonWeek))
        {
            return null;
        }

        // Мягкий режим: рамка режет слоты, но сохранение графика не блокируется.
        if (kind is PlaceKind.SoloStudio or PlaceKind.Home or PlaceKind.Mobile)
        {
            return null;
        }

        // Кривой набор отклонит домен своим 400: не подменяем ошибку запроса конфликтом.
        if (!IsWellFormedDaySet(days))
        {
            return null;
        }

        var outsideDays = FindOutsideDays(days, salonHours);
        if (outsideDays.Count == 0)
        {
            return null;
        }

        return Error.Conflict(
                ApiErrorCodes.Schedule.OutsideSalonHours,
                BuildMessage(days, salonWeek, outsideDays))
            with
            {
                InvalidField = nameof(days)
            };
    }

    /// <summary>
    /// Дни недели, в которые график мастера выходит за часы салона.
    /// </summary>
    /// <remarks>
    /// Одна реализация правила на два вызова: сам <see cref="Check"/> и подсчёт мастеров,
    /// чьи графики вылезли за новую рамку после смены часов салона. Нарушение — выходной
    /// салона, начало раньше открытия или конец позже закрытия. Неполная неделя салона
    /// читается как «не задано» и нарушений не даёт. Касание границ нарушением
    /// не считается. Дни возвращаются без повторов, в порядке Monday..Sunday.
    /// </remarks>
    /// <param name="days">Недельный шаблон мастера.</param>
    /// <param name="salonHours">
    /// Часы салона; любой набор, кроме ровно семи разных дней, — «не задано».
    /// </param>
    /// <returns>Дни-нарушения в порядке Monday..Sunday; пустой список — график внутри рамки.</returns>
    public static IReadOnlyList<DayOfWeek> FindOutsideDays(
        IReadOnlyCollection<WorkingDaySchedule> days,
        IReadOnlyCollection<SalonWorkingHours> salonHours)
    {
        ArgumentNullException.ThrowIfNull(days);
        ArgumentNullException.ThrowIfNull(salonHours);

        if (days.Count == 0 || !SalonHoursWeek.TryGetWeek(salonHours, out var salonWeek))
        {
            return [];
        }

        var daysByDay = days
            .GroupBy(day => day.DayOfWeek)
            .ToDictionary(group => group.Key, group => group.First());

        var outsideDays = new List<DayOfWeek>();

        foreach (var salonDay in salonWeek)
        {
            if (!daysByDay.TryGetValue(salonDay.DayOfWeek, out var barberDay) || barberDay.IsDayOff)
            {
                continue;
            }

            if (salonDay.IsDayOff
                || barberDay.StartTime < salonDay.StartTime
                || barberDay.EndTime > salonDay.EndTime)
            {
                outsideDays.Add(salonDay.DayOfWeek);
            }
        }

        return outsideDays;
    }

    /// <summary>
    /// Валиден ли набор дней мастера, который гард имеет право проверять.
    /// </summary>
    /// <remarks>
    /// Разрешены два размера: один день — добавление дня недели, семь — замена всей недели.
    /// Любое другое количество, повтор дня или рабочий день с концом не позже начала —
    /// невалидный запрос: его отклоняет домен своим <c>400</c>, а не гард конфликтом.
    /// </remarks>
    private static bool IsWellFormedDaySet(IReadOnlyCollection<WorkingDaySchedule> days)
        => days.Count is 1 or Constants.DAYS_IN_WEEK
           && days.Select(day => day.DayOfWeek).Distinct().Count() == days.Count
           && days.All(day => day.IsDayOff || day.EndTime > day.StartTime);

    /// <summary>
    /// Текст конфликта: перечисляет дни-нарушения и обе вилки времени.
    /// </summary>
    /// <remarks>
    /// Формат — как в примере из задачи:
    /// <c>Tuesday 10:00–21:00 is outside the salon hours 10:00–20:00; Friday is a day off
    /// in the salon.</c> Дни с разными причинами собираются в одну строку через <c>; </c>.
    /// Неделя салона уже проверена полной, поэтому строка на каждый день-нарушение есть.
    /// </remarks>
    private static string BuildMessage(
        IReadOnlyCollection<WorkingDaySchedule> days,
        IReadOnlyList<WorkingDaySchedule> salonWeek,
        IReadOnlyList<DayOfWeek> outsideDays)
    {
        var daysByDay = days
            .GroupBy(day => day.DayOfWeek)
            .ToDictionary(group => group.Key, group => group.First());

        var salonByDay = salonWeek.ToDictionary(day => day.DayOfWeek);

        var parts = new List<string>(outsideDays.Count);

        foreach (var day in outsideDays)
        {
            var barberDay = daysByDay[day];
            var salonDay = salonByDay[day];

            if (salonDay.IsDayOff)
            {
                parts.Add($"{day} is a day off in the salon");
            }
            else
            {
                parts.Add(
                    $"{day} {FormatTime(barberDay.StartTime)}–{FormatTime(barberDay.EndTime)} "
                    + $"is outside the salon hours "
                    + $"{FormatTime(salonDay.StartTime)}–{FormatTime(salonDay.EndTime)}");
            }
        }

        // Точка одна на всю фразу: как в примере «…10:00–20:00; Friday is a day off…».
        return string.Join("; ", parts) + ".";
    }

    /// <summary>
    /// Время в формате <c>HH:mm</c> без привязки к культуре процесса.
    /// </summary>
    private static string FormatTime(TimeOnly time)
        => time.ToString("HH:mm", CultureInfo.InvariantCulture);
}
