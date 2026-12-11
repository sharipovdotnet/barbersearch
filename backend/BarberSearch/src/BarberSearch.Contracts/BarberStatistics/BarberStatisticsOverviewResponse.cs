namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Плитки обзора периода: визиты, оборот, средний чек, созданные брони, отмены и неявки.
/// </summary>
/// <remarks>
/// <para>
/// <c>visits</c> — только завершённые визиты (<c>Completed</c>) с локальным началом в периоде.
/// <c>turnover</c> — сумма их цен: это оборот, а не выручка, потому что платформа денег
/// не принимает и комиссии не считает. <c>averageCheck</c> — оборот, делённый на визиты;
/// при нуле визитов приходит <c>null</c>, а не <c>0</c>, иначе средний чек выглядел бы
/// посчитанным.
/// </para>
/// <para>
/// <c>bookingsCreated</c> — все брони, созданные в периоде, любого статуса, включая будущие
/// и отменённые. <c>cancellations</c> — отменённые по началу в периоде. <c>previous</c> —
/// те же шесть полей за предыдущий период или <c>null</c> при <c>compare=false</c>.
/// </para>
/// </remarks>
/// <param name="Visits">Завершённые визиты с началом в периоде.</param>
/// <param name="Turnover">Оборот по завершённым визитам в рублях; это не выручка.</param>
/// <param name="AverageCheck">Оборот на визит или <c>null</c>, если визитов не было.</param>
/// <param name="BookingsCreated">Созданные в периоде брони любого статуса.</param>
/// <param name="Cancellations">Отменённые визиты с началом в периоде.</param>
/// <param name="NoShow">Неявки: число, знаменатель и доля.</param>
/// <param name="Previous">Значения предыдущего периода или <c>null</c> при <c>compare=false</c>.</param>
public sealed record BarberStatisticsOverviewResponse(
    int Visits,
    decimal Turnover,
    decimal? AverageCheck,
    int BookingsCreated,
    int Cancellations,
    BarberStatisticsNoShowResponse NoShow,
    BarberStatisticsOverviewValuesResponse? Previous);
