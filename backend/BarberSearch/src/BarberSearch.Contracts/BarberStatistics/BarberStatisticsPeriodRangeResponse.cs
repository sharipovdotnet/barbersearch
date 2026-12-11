namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Границы предыдущего периода сравнения.
/// </summary>
/// <remarks>
/// Период той же длины, что и текущий, сдвинутый назад и включительный по обеим датам:
/// <c>from</c> = начало текущего периода минус его длина, <c>to</c> = день перед
/// началом текущего периода. Даты — локальные календарные дни салона.
/// </remarks>
/// <param name="From">Первый день предыдущего периода включительно.</param>
/// <param name="To">Последний день предыдущего периода включительно.</param>
public sealed record BarberStatisticsPeriodRangeResponse(DateOnly From, DateOnly To);
