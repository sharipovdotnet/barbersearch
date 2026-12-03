namespace BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;

/// <summary>
/// Один день недельного шаблона часов работы салона.
/// </summary>
/// <remarks>
/// Время — локальное время салона. Для выходного дня оно не значимо и сохраняется как
/// <see cref="TimeOnly.MinValue"/>; для рабочего дня конец обязан быть позже начала.
/// </remarks>
/// <param name="DayOfWeek">День недели.</param>
/// <param name="IsDayOff">Салон в этот день недели не работает.</param>
/// <param name="StartTime">Начало работы салона.</param>
/// <param name="EndTime">Окончание работы салона.</param>
public record SalonWorkingHoursDayRequest(
    DayOfWeek DayOfWeek,
    bool IsDayOff,
    TimeOnly StartTime,
    TimeOnly EndTime);
