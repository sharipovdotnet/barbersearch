namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Неявки периода с знаменателем: доля без базы не означает ничего.
/// </summary>
/// <remarks>
/// <para>
/// <c>count</c> — визиты со статусом <c>NoShow</c> и локальным началом в периоде;
/// <c>sample</c> — знаменатель: завершённые плюс неявившиеся. <c>rate</c> =
/// <c>count / sample</c>, три знака после запятой, и <c>null</c> при нулевом
/// знаменателе. <c>0</c> вместо <c>null</c> запрещён: это разные утверждения
/// «неявок не было» и «считать не по чему».
/// </para>
/// </remarks>
/// <param name="Count">Число неявок в периоде.</param>
/// <param name="Sample">Знаменатель: завершённые плюс неявившиеся визиты периода.</param>
/// <param name="Rate">Доля неявок от <c>0</c> до <c>1</c> или <c>null</c> при нулевом знаменателе.</param>
public sealed record BarberStatisticsNoShowResponse(
    int Count,
    int Sample,
    decimal? Rate);
