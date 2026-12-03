using BarberSearch.Domain.Common;
using CSharpFunctionalExtensions;
using Shared;
using Entity = BarberSearch.Domain.Common.Entity;

namespace BarberSearch.Domain.Salons;

/// <summary>
/// Часы работы салона: день недели и интервал. Дочерняя сущность агрегата
/// <see cref="Salon"/> — это рамка, внутри которой мастер обязан держать свой график.
/// </summary>
/// <remarks>
/// Семь строк по дням недели — рамка задана, ноль строк — «не задано» (ограничений нет).
/// Другое количество строк — повреждённые данные: читаются как «не задано».
/// Выходной салона — <see cref="IsDayOff"/> = <c>true</c>; время в этом случае не значимо
/// и обнулено.
/// </remarks>
public class SalonWorkingHours : Entity
{
    public Guid SalonId { get; private set; }

    public DayOfWeek DayOfWeek { get; private set; }

    public TimeOnly StartTime { get; private set; }
    public TimeOnly EndTime { get; private set; }

    /// <summary>
    /// Салон в этот день недели не работает. Рамка для графика мастера в этот день пуста:
    /// рабочее расписание мастера на такой день не сохраняется.
    /// </summary>
    public bool IsDayOff { get; private set; }

    // Навигация внутри агрегата (ребёнок -> родитель): нужна EF Core для связи.
    public Salon Salon { get; private set; } = null!;

    private SalonWorkingHours()
    {
    }

    private SalonWorkingHours(
        Guid salonId,
        DayOfWeek dayOfWeek,
        TimeOnly startTime,
        TimeOnly endTime,
        bool isDayOff)
    {
        SalonId = salonId;
        DayOfWeek = dayOfWeek;
        StartTime = startTime;
        EndTime = endTime;
        IsDayOff = isDayOff;
    }

    /// <summary>
    /// Создаёт часы от имени агрегата <c>Salon</c>.
    /// </summary>
    internal static SalonWorkingHours Create(
        Guid salonId,
        DayOfWeek dayOfWeek,
        TimeOnly startTime,
        TimeOnly endTime,
        bool isDayOff)
        => new(salonId, dayOfWeek, startTime, endTime, isDayOff);

    /// <summary>
    /// Помечает день недели нерабочим. Время обнуляется: рамки в этот день нет.
    /// </summary>
    internal UnitResult<Failure> SetDayOff()
    {
        IsDayOff = true;
        StartTime = TimeOnly.MinValue;
        EndTime = TimeOnly.MinValue;
        MarkUpdated();

        return DomainErrors.Ok();
    }

    /// <summary>
    /// Задаёт часы работы в день недели. Конец обязан быть позже начала.
    /// </summary>
    internal UnitResult<Failure> SetWorkingHours(TimeOnly startTime, TimeOnly endTime)
    {
        if (endTime <= startTime)
        {
            return DomainErrors.Fail(Error.Validation(
                "salonWorkingHours.setWorkingHours.timeRange",
                DomainMessages.WORKING_SCHEDULE_END_TIME_NOT_AFTER_START,
                nameof(endTime)));
        }

        StartTime = startTime;
        EndTime = endTime;
        IsDayOff = false;

        MarkUpdated();

        return DomainErrors.Ok();
    }
}
