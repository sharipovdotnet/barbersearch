using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;
using BarberSearch.Domain.Salons;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.Salons.UpdateSalonWorkingHours;

/// <summary>
/// Обработчик запроса <see cref="GetSalonWorkingHoursQuery"/>.
/// </summary>
/// <remarks>
/// Часы читаются из уже загруженного агрегата <see cref="Salon"/> — отдельный запрос
/// к таблице часов не нужен: репозиторий тянет коллекцию вместе с корнем.
/// <para>
/// Ноль строк — «не задано», ответ — пустой массив. Повреждённый набор (не семь разных
/// дней недели) читается так же, как его читает гард рамки: ограничений нет, слоты
/// не роняются, в журнал пишется ошибка. Ответ с семью днями всегда упорядочен
/// Monday..Sunday, поэтому клиент не сортирует его сам.
/// </para>
/// </remarks>
public sealed class GetSalonWorkingHoursHandler
    : IQueryHandler<SalonWorkingHoursResponse, GetSalonWorkingHoursQuery>
{
    private readonly ISalonRepository _repository;
    private readonly ILogger<GetSalonWorkingHoursHandler> _logger;

    public GetSalonWorkingHoursHandler(
        ISalonRepository repository,
        ILogger<GetSalonWorkingHoursHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(logger);

        _repository = repository;
        _logger = logger;
    }

    public async Task<Result<SalonWorkingHoursResponse, Failure>> Handle(
        GetSalonWorkingHoursQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var salonResult = await _repository.GetByIdAsync(query.SalonId, cancellationToken);
        if (salonResult.IsFailure)
        {
            return salonResult.Error;
        }

        var salon = salonResult.Value;

        if (salon.WorkingHours.Count == 0)
        {
            return new SalonWorkingHoursResponse([]);
        }

        // Другое количество или повтор дня — повреждённые данные: читаем как «не задано»,
        // ровно как это делает SalonHoursGuard, и не роняем чтение салона.
        if (!SalonHoursWeek.TryGetWeek(salon.WorkingHours, out var week))
        {
            _logger.LogError(
                "Salon {SalonId} has a damaged working hours set: {Rows} rows. Reading it as not set.",
                salon.Id,
                salon.WorkingHours.Count);

            return new SalonWorkingHoursResponse([]);
        }

        var days = week
            .Select(day => new BarberScheduleDayResponse(
                day.DayOfWeek,
                day.IsDayOff,
                day.StartTime,
                day.EndTime))
            .ToList();

        return new SalonWorkingHoursResponse(days);
    }
}
