namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Один день недели: визиты, сколько раз день встретился в периоде и среднее за день.
/// </summary>
/// <remarks>
/// <para>
/// <c>weekday</c> — номер дня по ISO: <c>1</c> — понедельник, <c>7</c> — воскресенье.
/// Дней в ответе ровно семь, по возрастанию номера, без дублей.
/// </para>
/// <para>
/// <c>occurrences</c> — сколько раз этот день недели встретился в периоде. В периоде
/// короче недели у части дней бывает <c>0</c>; при периоде от семи дней всегда больше нуля.
/// <c>average</c> = <c>visits / occurrences</c> с двумя знаками и <c>null</c> при нулевом
/// <c>occurrences</c>: делить на ноль не на что, а <c>0</c> исказил бы картину.
/// </para>
/// </remarks>
/// <param name="Weekday">Номер дня недели по ISO от <c>1</c> (понедельник) до <c>7</c> (воскресенье).</param>
/// <param name="Visits">Завершённые визиты периода, попавшие на этот день недели.</param>
/// <param name="Occurrences">Сколько раз день недели встретился в периоде; может быть <c>0</c>.</param>
/// <param name="Average">Визитов на один такой день или <c>null</c> при <c>occurrences = 0</c>.</param>
public sealed record BarberStatisticsWeekdayResponse(
    int Weekday,
    int Visits,
    int Occurrences,
    decimal? Average);
