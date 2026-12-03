using BarberSearch.Contracts.BarberProfiles.BarberSchedule;

namespace BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;

/// <summary>
/// Часы работы салона: рамка для графиков мастеров.
/// </summary>
/// <remarks>
/// Время — локальное время салона, а не UTC. Пустой <see cref="WorkingHours"/> означает,
/// что часы <b>не заданы</b>: ограничений нет, мастера работают как раньше. Ноль или
/// <c>null</c> строк — это «не задано», а не «салон всегда закрыт»: выходной конкретного
/// дня приходит строкой с <see cref="BarberScheduleDayResponse.IsDayOff"/> = <c>true</c>.
/// </remarks>
/// <param name="WorkingHours">
/// Семь дней недельного шаблона или пустой список, если часы не заданы.
/// </param>
public record SalonWorkingHoursResponse(
    IReadOnlyList<BarberScheduleDayResponse> WorkingHours);
