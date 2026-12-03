using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;
using BarberSearch.Domain.Salons;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.Salons.UpdateSalonWorkingHours;

/// <summary>
/// Обработчик команды <see cref="UpdateSalonWorkingHoursCommand"/>.
/// </summary>
/// <remarks>
/// Часы меняет администратор или владелец салона; чужой салон — <c>403 auth.forbidden</c>,
/// аноним — <c>401 auth.unauthorized</c>. Мастер часами не управляет: иначе он раздвинул бы
/// рамку под свой график.
/// <para>
/// Смена часов не блокируется графиками: после записи агрегата обработчик возвращает список
/// мастеров, чьи сохранённые графики не помещаются в новую рамку. Сравнение делает та же
/// функция <see cref="SalonHoursGuard.FindOutsideDays"/>, что и <c>409</c> на записи графика,
/// поэтому список дней совпадает с ответом на попытку сохранить такой график.
/// </para>
/// </remarks>
public class UpdateSalonWorkingHoursHandler
    : ICommandHandler<SalonWorkingHoursUpdateResponse, UpdateSalonWorkingHoursCommand>
{
    private readonly ISalonRepository _repository;
    private readonly ICurrentUser _currentUser;
    private readonly ILogger<UpdateSalonWorkingHoursHandler> _logger;

    public UpdateSalonWorkingHoursHandler(
        ISalonRepository repository,
        ICurrentUser currentUser,
        ILogger<UpdateSalonWorkingHoursHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(logger);

        _repository = repository;
        _currentUser = currentUser;
        _logger = logger;
    }

    /// <summary>
    /// Загружает салон, проверяет право правки, заменяет часы, считает затронутых мастеров
    /// и сохраняет агрегат.
    /// </summary>
    /// <remarks>
    /// Сначала читаются графики мастеров, и только потом меняется рамка: если чтение упало,
    /// отслеживаемый агрегат остаётся нетронутым, а клиент получает ошибку и повторяет правку.
    /// Затронутые считаются по уже заменённой рамке, но до сохранения: они нужны в ответе,
    /// а не в базе. Мастер без сохранённого графика за рамку не выходит: продавать ему нечего.
    /// </remarks>
    public async Task<Result<SalonWorkingHoursUpdateResponse, Failure>> Handle(
        UpdateSalonWorkingHoursCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var salonResult = await _repository.GetByIdAsync(command.SalonId, cancellationToken);
        if (salonResult.IsFailure)
        {
            return salonResult.Error;
        }

        var salon = salonResult.Value;

        var allowed = _currentUser.EnsureCanManageSalon(salon);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        var schedulesResult = await _repository.GetBarberSchedulesForSalonAsync(
            salon.Id,
            cancellationToken);
        if (schedulesResult.IsFailure)
        {
            return schedulesResult.Error;
        }

        var replaced = salon.ReplaceWorkingHours(command.Days);
        if (replaced.IsFailure)
        {
            return replaced.Error;
        }

        var affected = FindAffectedBarbers(schedulesResult.Value, salon.WorkingHours);

        var saved = await _repository.UpdateAsync(salon, cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        _logger.LogInformation("Salon {SalonId} working hours have been replaced.", salon.Id);

        return new SalonWorkingHoursUpdateResponse(affected);
    }

    /// <summary>
    /// Мастера, чьи графики не помещаются в новые часы салона.
    /// </summary>
    /// <remarks>
    /// Граница рамки касанием не считается: визит, заканчивающийся ровно в закрытие, —
    /// норма. Дни приходят в порядке Monday..Sunday, как их возвращает гард.
    /// </remarks>
    private static List<SalonHoursViolationResponse> FindAffectedBarbers(
        IReadOnlyList<BarberScheduleSnapshot> schedules,
        IReadOnlyCollection<SalonWorkingHours> salonHours)
    {
        var affected = new List<SalonHoursViolationResponse>();

        foreach (var schedule in schedules)
        {
            var outsideDays = SalonHoursGuard.FindOutsideDays(schedule.Days, salonHours);

            if (outsideDays.Count == 0)
            {
                continue;
            }

            affected.Add(new SalonHoursViolationResponse(
                schedule.BarberProfileId,
                schedule.DisplayName,
                outsideDays));
        }

        return affected;
    }
}
