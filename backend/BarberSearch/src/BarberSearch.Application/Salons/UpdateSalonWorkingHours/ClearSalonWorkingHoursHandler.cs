using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.Salons.UpdateSalonWorkingHours;

/// <summary>
/// Обработчик команды <see cref="ClearSalonWorkingHoursCommand"/>.
/// </summary>
/// <remarks>
/// Снимает рамку администратор или владелец салона; чужой салон — <c>403 auth.forbidden</c>,
/// аноним — <c>401 auth.unauthorized</c>. Снятие рамки не трогает ModerationStatus,
/// IsActive и Kind и не отменяет уже сохранённые графики мастеров.
/// </remarks>
public class ClearSalonWorkingHoursHandler : ICommandHandler<ClearSalonWorkingHoursCommand>
{
    private readonly ISalonRepository _repository;
    private readonly ICurrentUser _currentUser;
    private readonly ILogger<ClearSalonWorkingHoursHandler> _logger;

    public ClearSalonWorkingHoursHandler(
        ISalonRepository repository,
        ICurrentUser currentUser,
        ILogger<ClearSalonWorkingHoursHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(logger);

        _repository = repository;
        _currentUser = currentUser;
        _logger = logger;
    }

    /// <summary>
    /// Загружает салон, проверяет право правки, снимает часы и сохраняет агрегат.
    /// </summary>
    public async Task<UnitResult<Failure>> Handle(
        ClearSalonWorkingHoursCommand command,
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

        // ClearWorkingHours доменных правил не имеет, но сигнатура домена оставлена
        // единой с ReplaceWorkingHours — результат проверяется, чтобы не терять ошибку.
        var cleared = salon.ClearWorkingHours();
        if (cleared.IsFailure)
        {
            return cleared.Error;
        }

        var saved = await _repository.UpdateAsync(salon, cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        _logger.LogInformation("Salon {SalonId} working hours have been cleared.", salon.Id);

        return UnitResult.Success<Failure>();
    }
}
