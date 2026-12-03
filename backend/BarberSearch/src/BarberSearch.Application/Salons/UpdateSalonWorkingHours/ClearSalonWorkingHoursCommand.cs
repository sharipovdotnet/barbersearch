using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.Salons.UpdateSalonWorkingHours;

/// <summary>
/// Команда снятия часов работы салона: рамки снова нет, ограничений для мастеров нет.
/// </summary>
/// <remarks>
/// Ноль строк — «не задано», а не «салон всегда закрыт»: выходной конкретного дня приходит
/// строкой с признаком выходного. Снятие рамки уже сохранённые графики мастеров не отменяет.
/// </remarks>
/// <param name="SalonId">Идентификатор салона.</param>
public record ClearSalonWorkingHoursCommand(Guid SalonId) : ICommand;
