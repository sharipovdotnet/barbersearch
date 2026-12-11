namespace BarberSearch.Application.BarberStatistics;

/// <summary>
/// Проверенные границы периода статистики мастера и момент расчёта.
/// </summary>
/// <remarks>
/// <para>
/// Период задан <b>локальными календарными днями салона</b>, обе границы включены; длина
/// считается арифметикой <see cref="DateOnly"/>, поэтому «день» остаётся календарным днём
/// и на переходах на летнее время (23 или 25 часов). Предыдущий период той же длины
/// считается всегда: обработчик прячет его в ответе при <c>compare=false</c>, а SQL
/// остаётся одним и тем же.
/// </para>
/// <para>
/// UTC-границ здесь нет сознательно: «правильной» UTC-границы при переходе на летнее время
/// не существует, а грубое UTC-окно ±1 суток отсекло бы нужные визиты или захватило лишние.
/// Поэтому период в SQL задаётся локальными датами, а не пересчитанными моментами.
/// </para>
/// </remarks>
/// <param name="BarberProfileId">Профиль мастера из claim'а; он же область всех чтений.</param>
/// <param name="SalonId">Салон для сужения агрегатов по броням или <c>null</c> для всех салонов.</param>
/// <param name="From">Первый локальный день периода включительно.</param>
/// <param name="To">Последний локальный день периода включительно.</param>
/// <param name="Compare">Нужно ли сравнивать с предыдущим периодом.</param>
/// <param name="Now">Момент расчёта из <see cref="TimeProvider"/>; не системные часы.</param>
public sealed record BarberStatisticsFilters(
    Guid BarberProfileId,
    Guid? SalonId,
    DateOnly From,
    DateOnly To,
    bool Compare,
    DateTimeOffset Now)
{
    /// <summary>
    /// Предел длины периода: год включительно. Больше — ошибка периода, а не молчаливое
    /// усечение: подмена запрошенного диапазона исказила бы числа.
    /// </summary>
    public const int MAX_DAYS = 366;

    /// <summary>Число дней периода, включая обе границы.</summary>
    public int Days => To.DayNumber - From.DayNumber + 1;

    /// <summary>
    /// Первый день предыдущего периода той же длины: <c>from − days</c>.
    /// </summary>
    public DateOnly PreviousFrom => From.AddDays(-Days);

    /// <summary>Последний день предыдущего периода: <c>from − 1 день</c>.</summary>
    public DateOnly PreviousTo => From.AddDays(-1);
}
