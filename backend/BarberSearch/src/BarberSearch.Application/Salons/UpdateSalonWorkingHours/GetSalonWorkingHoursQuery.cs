using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;

namespace BarberSearch.Application.Salons.UpdateSalonWorkingHours;

/// <summary>
/// Часы работы салона: семь дней недельного шаблона или пустой список, если не заданы.
/// </summary>
/// <remarks>
/// Чтение открыто анонимно, как каталог: часы не чувствительны, а публичная карточка будет
/// показывать их в следующей фазе. Пустой массив означает «не задано» — ограничений нет,
/// это не «салон всегда закрыт». Время — локальное время салона, а не UTC.
/// </remarks>
/// <param name="SalonId">Идентификатор салона.</param>
public record GetSalonWorkingHoursQuery(Guid SalonId) : IQuery<SalonWorkingHoursResponse>;
