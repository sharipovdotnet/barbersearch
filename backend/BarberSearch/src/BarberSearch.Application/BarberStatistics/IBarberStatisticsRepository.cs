namespace BarberSearch.Application.BarberStatistics;

/// <summary>
/// Чтение статистики мастера: cross-aggregate агрегаты по броням, клиентам, профилю,
/// салонам, услугам и отзывам.
/// </summary>
/// <remarks>
/// <para>
/// Отдельный репозиторий, как у админской статистики: срез читает несколько агрегатов сразу
/// и не принадлежит ни одному из них. EF в Application не протекает — интерфейс возвращает
/// чистые записи, а SQL живёт в Infrastructure.Postgresql.
/// </para>
/// <para>
/// Все чтения последовательные: <c>DbContext</c> не потокобезопасен, поэтому
/// <c>Task.WhenAll</c> здесь запрещён. Репозиторий не решает, что показать при
/// <c>compare=false</c>, — он всегда считает предыдущий период, а обработчик прячет его
/// при маппинге контракта.
/// </para>
/// <para>
/// Период передаётся локальными датами, а не UTC-границами: пояс салона разрешается внутри
/// первого чтения, и тем же поясом считаются все остальные запросы снимка.
/// </para>
/// </remarks>
public interface IBarberStatisticsRepository
{
    /// <summary>
    /// Считает все секции статистики мастера за период одним последовательным проходом.
    /// </summary>
    /// <param name="filters">Проверенный период, предыдущий период и момент расчёта.</param>
    /// <param name="ct">Токен отмены.</param>
    /// <returns>Сырые агрегаты без округления, долей и хвоста «Остальные».</returns>
    Task<BarberStatisticsSnapshot> ReadAsync(
        BarberStatisticsFilters filters,
        CancellationToken ct);
}
