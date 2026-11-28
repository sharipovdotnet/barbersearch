using BarberSearch.Application.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;

namespace BarberSearch.Application.Common;

/// <summary>
/// Свободные старты визита на локальную дату салона — чистая функция без базы и без «сейчас».
/// </summary>
/// <remarks>
/// <para>
/// Сетка строится не «от открытия дня с фиксированным шагом», а по свободным окнам: рабочий
/// день минус отпуска минус активные брони. В каждом окне слоты идут от его начала — то есть
/// первый из них примыкает к концу предыдущего визита, — а последний примыкает к следующему
/// визиту. Поэтому клиенту предлагается время, которое заполняет день без дыры перед собой,
/// а не только «круглые» часы от открытия: после брони 12:00–12:30 часовая услуга получает
/// 12:30, хотя при фиксированной сетке от 10:00 её там не было бы.
/// </para>
/// <para>
/// Границы рабочего интервала считаются в часовом поясе салона (<c>Salon.TimeZoneId</c>)
/// и только затем переводятся в UTC — неявного UTC-сдвига нет. Дыра перехода на летнее
/// время пропускается (несуществующее локальное время нельзя перевести в UTC), а повтор
/// часа дедуплицируется по UTC-инстанту.
/// </para>
/// <para>
/// Прошедшие слоты здесь не фильтруются: у публичных слотов, у слотов переноса и у ручной
/// записи барбера разные источники «сейчас», поэтому фильтр — дело вызывающего. Отпуска
/// и занятость, наоборот, входят сюда: без них «свободный» слот мог бы пересечься
/// с чужим визитом.
/// </para>
/// </remarks>
public static class SlotGrid
{
    /// <summary>
    /// Свободные старты сетки на локальную дату: визит вместе с буфером после него помещается
    /// в свободное окно дня, не пересекается с отпуском и активной бронью, а начало идёт
    /// с шагом «длительность + буфер» или примыкает к границе окна.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Шаг сетки — <c>durationMinutes + bufferMinutes</c>, а <c>EndAt</c> слота — конец визита
    /// (<c>durationMinutes</c>). Буфер нужен, чтобы следующий клиент не сел вплотную: он
    /// резервирует время после визита и входит в правый стык окна, поэтому последний визит
    /// дня заканчивается на буфер раньше закрытия — мастер успевает убрать рабочее место
    /// к закрытию. Это осознанная цена простоты: буфер после последнего визита тоже
    /// резервируется.
    /// </para>
    /// <para>
    /// Неразрешимый пояс и неположительная длительность дают пустую сетку: это исторические
    /// или повреждённые данные, а решение «какой код вернуть» принимает вызывающий обработчик
    /// (у публичных слотов и у переноса он разный). Отрицательный буфер защитно считается
    /// нулевым: схема его не допускает, но сетка не должна на нём ломаться.
    /// </para>
    /// </remarks>
    /// <param name="date">Локальная дата салона.</param>
    /// <param name="timeZoneId">IANA-идентификатор пояса салона.</param>
    /// <param name="startTime">Начало рабочего дня по локальному времени салона.</param>
    /// <param name="endTime">Окончание рабочего дня по локальному времени салона.</param>
    /// <param name="durationMinutes">Длительность визита в минутах.</param>
    /// <param name="timeOffs">Отпуска барбера, пересекающиеся с окном вокруг даты.</param>
    /// <param name="busy">Активные брони барбера на эту дату: их время уже занято.</param>
    /// <param name="bufferMinutes">
    /// Перерыв между клиентами в минутах: прибавляется к шагу сетки и к правому стыку окна,
    /// но не к <c>EndAt</c> слота.
    /// </param>
    public static IReadOnlyList<BarberSlotResponse> Legal(
        DateOnly date,
        string timeZoneId,
        TimeOnly startTime,
        TimeOnly endTime,
        int durationMinutes,
        IReadOnlyList<TimeOffInterval> timeOffs,
        IReadOnlyList<BusyInterval> busy,
        int bufferMinutes = 0)
    {
        ArgumentNullException.ThrowIfNull(timeOffs);
        ArgumentNullException.ThrowIfNull(busy);

        if (durationMinutes <= 0)
        {
            return [];
        }

        if (!SalonTimeZone.TryResolve(timeZoneId, out var timeZone))
        {
            return [];
        }

        var workStart = date.ToDateTime(startTime);
        var workEnd = date.ToDateTime(endTime);

        if (workEnd <= workStart)
        {
            return [];
        }

        var buffer = bufferMinutes > 0 ? bufferMinutes : 0;
        var visitDuration = TimeSpan.FromMinutes(durationMinutes);
        var step = TimeSpan.FromMinutes(durationMinutes + buffer);
        var blocked = MergeBlocked(timeOffs, busy, timeZone, workStart, workEnd);
        var slots = new List<BarberSlotResponse>();
        var seen = new HashSet<DateTimeOffset>();
        var cursor = workStart;

        foreach (var (blockedStart, blockedEnd) in blocked)
        {
            AddSegment(cursor, blockedStart);
            cursor = blockedEnd > cursor ? blockedEnd : cursor;
        }

        AddSegment(cursor, workEnd);

        // Дедупликация по UTC при переходе на зимнее время может нарушить локальный порядок,
        // поэтому итог сортируется по абсолютному моменту, а не по порядку добавления.
        slots.Sort((left, right) => left.StartAt.CompareTo(right.StartAt));

        return slots;

        // Свободное окно [segmentStart, segmentEnd) в локальном времени салона.
        void AddSegment(DateTime segmentStart, DateTime segmentEnd)
        {
            if (segmentEnd <= segmentStart || segmentEnd - segmentStart < step)
            {
                return;
            }

            // Первый слот окна примыкает к его началу: это конец предыдущей брони,
            // конец отпуска или открытие дня — перед таким визитом дыры не будет.
            // Шаг включает буфер, поэтому следующий клиент не садится вплотную
            // к предыдущему визиту.
            for (var localStart = segmentStart;
                 localStart + step <= segmentEnd;
                 localStart += step)
            {
                AddSlot(localStart);
            }

            // Последний слот примыкает к концу окна: следующий визит начнётся сразу после него.
            // Совпадение с шагом отсекает дедупликация, поэтому проверять кратность не нужно.
            AddSlot(segmentEnd - step);
        }

        void AddSlot(DateTime localStart)
        {
            // Конец слота — конец визита, без буфера: буфер резервирует время после него
            // и уже учтён в шаге и в правом стыке окна.
            var localEnd = localStart + visitDuration;
            var slotStart = SalonTimeZone.ToUtc(localStart, timeZone);
            var slotEnd = SalonTimeZone.ToUtc(localEnd, timeZone);

            if (slotStart is null || slotEnd is null)
            {
                // Несуществующее локальное время (переход на летнее время) пропускается.
                return;
            }

            if (!seen.Add(slotStart.Value))
            {
                return;
            }

            slots.Add(new BarberSlotResponse(slotStart.Value, slotEnd.Value));
        }
    }

    /// <summary>
    /// Проверяет, помещается ли визит, начинающийся в <paramref name="startAt"/>, в день барбера
    /// вместе с буфером после него.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Нужен ручной записи: время, которое вводит барбер, не обязано быть стартом из сетки
    /// (клиент пришёл к 10:07), но визит обязан целиком лежать в рабочем дне и не пересекаться
    /// с отпуском или чужой бронью. Публичная запись так не проверяет: там время обязано
    /// совпасть со стартом из <see cref="Legal"/>, иначе клиент записался бы мимо сетки.
    /// </para>
    /// <para>
    /// Буфер проверяется зеркально сетке: визит вместе с перерывом после него обязан помещаться
    /// в рабочий день (<c>local start + duration + buffer &lt;= workEnd</c>), а с занятостью
    /// пересекается не только сам визит, но и его буфер — занятость приходит с уже расширенным
    /// на буфер концом, а пробник здесь тоже включает буфер. Отпуск — не визит, поэтому
    /// пересечение с ним считается по концу визита, без буфера.
    /// </para>
    /// <para>
    /// Конец визита считается по локальному времени салона (<c>local start + duration</c>),
    /// а не прибавлением минут к UTC: в день перевода часов это даёт ту же длительность
    /// по часам салона.
    /// </para>
    /// </remarks>
    /// <param name="date">Локальная дата салона.</param>
    /// <param name="timeZoneId">IANA-идентификатор пояса салона.</param>
    /// <param name="startTime">Начало рабочего дня по локальному времени салона.</param>
    /// <param name="endTime">Окончание рабочего дня по локальному времени салона.</param>
    /// <param name="durationMinutes">Длительность визита в минутах.</param>
    /// <param name="timeOffs">Отпуска барбера, пересекающиеся с окном вокруг даты.</param>
    /// <param name="busy">Активные брони барбера на эту дату.</param>
    /// <param name="startAt">Проверяемое начало визита.</param>
    /// <param name="slot">Слот с концом, посчитанным в поясе салона; только при <see cref="SlotFit.Fits"/>.</param>
    /// <param name="bufferMinutes">
    /// Перерыв между клиентами в минутах: входит в проверку окна и в пробник занятости,
    /// но не в <c>EndAt</c> слота. Отрицательное значение защитно считается нулевым.
    /// </param>
    public static SlotFit Fit(
        DateOnly date,
        string timeZoneId,
        TimeOnly startTime,
        TimeOnly endTime,
        int durationMinutes,
        IReadOnlyList<TimeOffInterval> timeOffs,
        IReadOnlyList<BusyInterval> busy,
        DateTimeOffset startAt,
        out BarberSlotResponse? slot,
        int bufferMinutes = 0)
    {
        ArgumentNullException.ThrowIfNull(timeOffs);
        ArgumentNullException.ThrowIfNull(busy);

        slot = null;

        if (durationMinutes <= 0 || !SalonTimeZone.TryResolve(timeZoneId, out var timeZone))
        {
            return SlotFit.OutsideSchedule;
        }

        var workStart = date.ToDateTime(startTime);
        var workEnd = date.ToDateTime(endTime);

        if (workEnd <= workStart)
        {
            return SlotFit.OutsideSchedule;
        }

        var buffer = bufferMinutes > 0 ? bufferMinutes : 0;
        var localStart = TimeZoneInfo.ConvertTime(startAt, timeZone).DateTime;
        var localEnd = localStart.AddMinutes(durationMinutes);
        var localProbeEnd = localEnd.AddMinutes(buffer);

        // Буфер резервирует время после визита, поэтому в рабочий день обязан помещаться
        // визит вместе с ним — иначе мастер не успеет закончить к закрытию.
        if (localStart < workStart || localProbeEnd > workEnd)
        {
            return SlotFit.OutsideSchedule;
        }

        var endAt = SalonTimeZone.ToUtc(localEnd, timeZone);
        var probeEnd = SalonTimeZone.ToUtc(localProbeEnd, timeZone);

        if (endAt is null || probeEnd is null)
        {
            return SlotFit.OutsideSchedule;
        }

        var endInstant = endAt.Value;

        // Отпуск — не визит: буфер вокруг него не нужен, пересечение считается по концу визита.
        if (timeOffs.Any(timeOff => timeOff.StartAt < endInstant && startAt < timeOff.EndAt))
        {
            return SlotFit.OutsideSchedule;
        }

        // Пробник включает буфер, а конец занятости уже расширен на него: следующий клиент
        // не садится вплотную к чужому визиту.
        if (busy.Any(interval => interval.StartAt < probeEnd.Value && startAt < interval.EndAt))
        {
            return SlotFit.Overlap;
        }

        slot = new BarberSlotResponse(startAt.ToUniversalTime(), endInstant);

        return SlotFit.Fits;
    }

    /// <summary>
    /// Переводит отпуска и занятость в локальное время салона, обрезает их рабочим днём
    /// и сливает пересекающиеся интервалы — из результата получаются свободные окна.
    /// </summary>
    private static List<(DateTime Start, DateTime End)> MergeBlocked(
        IReadOnlyList<TimeOffInterval> timeOffs,
        IReadOnlyList<BusyInterval> busy,
        TimeZoneInfo timeZone,
        DateTime workStart,
        DateTime workEnd)
    {
        var clipped = new List<(DateTime Start, DateTime End)>(timeOffs.Count + busy.Count);

        foreach (var (startAt, endAt) in timeOffs
                     .Select(interval => (interval.StartAt, interval.EndAt))
                     .Concat(busy.Select(interval => (interval.StartAt, interval.EndAt))))
        {
            var localStart = TimeZoneInfo.ConvertTime(startAt, timeZone).DateTime;
            var localEnd = TimeZoneInfo.ConvertTime(endAt, timeZone).DateTime;

            if (localEnd <= workStart || localStart >= workEnd)
            {
                continue;
            }

            var clippedStart = localStart < workStart ? workStart : localStart;
            var clippedEnd = localEnd > workEnd ? workEnd : localEnd;

            if (clippedEnd > clippedStart)
            {
                clipped.Add((clippedStart, clippedEnd));
            }
        }

        clipped.Sort((left, right) => left.Start.CompareTo(right.Start));

        var merged = new List<(DateTime Start, DateTime End)>(clipped.Count);

        foreach (var interval in clipped)
        {
            if (merged.Count > 0 && interval.Start <= merged[^1].End)
            {
                var last = merged[^1];
                merged[^1] = (last.Start, interval.End > last.End ? interval.End : last.End);
                continue;
            }

            merged.Add(interval);
        }

        return merged;
    }
}
