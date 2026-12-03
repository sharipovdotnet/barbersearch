using BarberSearch.Domain.WorkingSchedules;

namespace BarberSearch.Application.Salons;

/// <summary>
/// Снимок недельного графика мастера, прикреплённого к салону: кто это и в какие дни
/// он работает.
/// </summary>
/// <remarks>
/// Читается <see cref="ISalonRepository.GetBarberSchedulesForSalonAsync"/> и сравнивается
/// с часами салона через <c>SalonHoursGuard.FindOutsideDays</c>: одна реализация правила
/// на <c>409</c> при записи графика и на список затронутых после смены часов салона.
/// <para>
/// <see cref="Days"/> — только те дни, что уже сохранены у пары (барбер, салон); пустой
/// список означает «график не задан» — такой мастер за рамку не выходит, потому что
/// продавать ему нечего.
/// </para>
/// </remarks>
/// <param name="BarberProfileId">Идентификатор профиля мастера.</param>
/// <param name="DisplayName">Отображаемое имя мастера — строковое значение value object'а.</param>
/// <param name="Days">Дни недели с рабочими часами в локальном времени салона.</param>
public sealed record BarberScheduleSnapshot(
    Guid BarberProfileId,
    string DisplayName,
    IReadOnlyList<WorkingDaySchedule> Days);
