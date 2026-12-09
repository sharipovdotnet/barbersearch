using BarberSearch.Application.BarberProfiles.GetBarberSlots;
using BarberSearch.Application.Common;

namespace BarberSearch.Infrastructure.Postgresql.Repositories;

/// <summary>
/// Проверка «визит помещается в свободное окно салона» для фильтра поиска по времени.
/// </summary>
/// <remarks>
/// <para>
/// Чистая функция: ни базы, ни системных часов — «сейчас» приходит параметром, поэтому
/// правило проверяется unit-тестом без PostgreSQL. Внутри та же пара, что у сетки слотов:
/// <see cref="SalonHoursFrame.Apply"/> строит эффективный рабочий день (исключение на дату
/// уже выбрано вызывающим), а <see cref="SlotGrid.Fit"/> проверяет окно, отпуска, активные
/// брони, буфер профиля и дыру перехода на летнее время. Это держит семантику поиска и
/// карточки слотов единой.
/// </para>
/// <para>
/// В отличие от сетки, старт не обязан совпадать с её шагом: клиент вправе запросить
/// произвольное <c>HH:mm</c>, и проверяется фактическое свободное окно, а не выравнивание.
/// </para>
/// </remarks>
internal static class BarberSearchAvailability
{
    /// <summary>
    /// Помещается ли визит заданной длительности в рабочий день салона.
    /// </summary>
    /// <param name="date">Локальная дата салона.</param>
    /// <param name="time">Начало визита в стенных часах салона.</param>
    /// <param name="timeZone">Разрешённый часовой пояс салона.</param>
    /// <param name="isWorkingDay">Работает ли мастер в этот день до применения часов салона.</param>
    /// <param name="startTime">Начало окна мастера на эту дату.</param>
    /// <param name="endTime">Конец окна мастера на эту дату.</param>
    /// <param name="salonHours">Все строки часов салона; пусто — рамка не задана.</param>
    /// <param name="durationMinutes">Длительность визита в минутах.</param>
    /// <param name="bufferMinutes">Перерыв после визита в минутах; отрицательный считается нулевым.</param>
    /// <param name="timeOffs">Отпуска профиля в окне вокруг даты.</param>
    /// <param name="busy">
    /// Активные брони профиля; конец каждой уже расширен на буфер — как в
    /// <c>GetBarberSlotsHandler</c>.
    /// </param>
    /// <param name="now">Текущий момент UTC: старт обязан быть строго в будущем.</param>
    /// <returns><c>true</c>, если визит целиком помещается в свободное окно.</returns>
    public static bool IsVisitAvailable(
        DateOnly date,
        TimeOnly time,
        TimeZoneInfo timeZone,
        bool isWorkingDay,
        TimeOnly startTime,
        TimeOnly endTime,
        SalonHoursRow[] salonHours,
        int durationMinutes,
        int bufferMinutes,
        IReadOnlyList<TimeOffInterval> timeOffs,
        IReadOnlyList<BusyInterval> busy,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        ArgumentNullException.ThrowIfNull(salonHours);
        ArgumentNullException.ThrowIfNull(timeOffs);
        ArgumentNullException.ThrowIfNull(busy);

        var frame = SalonHoursFrame.Apply(
            date.DayOfWeek,
            isWorkingDay,
            startTime,
            endTime,
            salonHours);

        if (!frame.IsWorkingDay)
        {
            return false;
        }

        var startAt = SalonTimeZone.ToUtc(date.ToDateTime(time), timeZone);

        // Несуществующее локальное время (дыра перехода на летнее время) в UTC не
        // переводится: такой визит невозможен, а не «сдвигается» на час.
        if (startAt is null || startAt.Value <= now)
        {
            return false;
        }

        return SlotGrid.Fit(
            date,
            timeZone.Id,
            frame.StartTime,
            frame.EndTime,
            durationMinutes,
            timeOffs,
            busy,
            startAt.Value,
            out _,
            bufferMinutes) == SlotFit.Fits;
    }
}
