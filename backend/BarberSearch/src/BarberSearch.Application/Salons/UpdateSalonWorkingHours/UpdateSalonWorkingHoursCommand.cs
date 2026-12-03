using BarberSearch.Application.Abstractions;
using BarberSearch.Domain.WorkingSchedules;

namespace BarberSearch.Application.Salons.UpdateSalonWorkingHours;

/// <summary>
/// Команда замены часов работы салона: ровно семь дней недельного шаблона.
/// </summary>
/// <remarks>
/// Часы салона — рамка для графиков мастеров. Смена часов не блокируется и уже сохранённые
/// графики не отменяет: ответ перечисляет мастеров, чьи графики вылезли за новую рамку.
/// Время — локальное время салона, а не UTC. Невалидный набор дней (не семь, дубликат,
/// конец не позже начала) отклоняет домен своим <c>400</c>, команда его не нормализует.
/// </remarks>
/// <param name="SalonId">Идентификатор салона.</param>
/// <param name="Days">
/// Семь дней недельного шаблона; у выходного дня время не значимо.
/// </param>
public record UpdateSalonWorkingHoursCommand(
    Guid SalonId,
    IReadOnlyList<WorkingDaySchedule> Days) : ICommand;
