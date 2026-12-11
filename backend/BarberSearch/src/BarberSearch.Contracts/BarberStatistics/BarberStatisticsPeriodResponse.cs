namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Период расчёта: включительные локальные даты салона, длина в днях, пояс и
/// границы предыдущего периода.
/// </summary>
/// <remarks>
/// <para>
/// <c>from</c> и <c>to</c> — локальные календарные дни салона, обе границы включены.
/// <c>days</c> — длина периода включительно, то есть <c>to − from + 1</c>, а не разница дат.
/// </para>
/// <para>
/// <c>previous</c> — предыдущий период той же длины, сдвинутый назад: его <c>to</c> —
/// это <c>from − 1 день</c>, а <c>from</c> — <c>from − days</c>. При <c>compare=false</c>
/// приходит <c>null</c>: предыдущие числа в этом режиме не считаются.
/// </para>
/// </remarks>
/// <param name="From">Первый день периода включительно (локальная дата салона).</param>
/// <param name="To">Последний день периода включительно (локальная дата салона).</param>
/// <param name="Days">Длина периода в днях включительно; не меньше единицы.</param>
/// <param name="TimeZone">IANA-идентификатор пояса салона без пробелов.</param>
/// <param name="Previous">Границы предыдущего периода или <c>null</c> при <c>compare=false</c>.</param>
public sealed record BarberStatisticsPeriodResponse(
    DateOnly From,
    DateOnly To,
    int Days,
    string TimeZone,
    BarberStatisticsPeriodRangeResponse? Previous);
