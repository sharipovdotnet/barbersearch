namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Статистика барбера за период: обзор, динамика, дни недели, клиенты, услуги,
/// салоны, качество и «требуют внимания».
/// </summary>
/// <remarks>
/// <para>
/// Контракт агрегатный и только для чтения: ни имени, ни контактов клиента в нём нет.
/// Имена услуг и салонов публичны и остаются. Порядок секций совпадает с порядком
/// отрисовки на экране кабинета и менять его нельзя: фронтенд опирается на форму ответа.
/// </para>
/// <para>
/// Период задан локальными календарными днями салона, обе границы включены. Все доли —
/// от <c>0</c> до <c>1</c> либо <c>null</c>, когда знаменатель нулевой; неизвестное
/// значение не подменяется нулём. Деньги приходят числом в рублях и валютой <c>RUB</c>.
/// </para>
/// <para>
/// <c>quality</c> и <c>attention</c> — снимки профиля на момент расчёта, а не срез
/// периода; остальные секции считаются по визитам периода.
/// </para>
/// </remarks>
/// <param name="Period">Период расчёта, его длина, пояс и границы предыдущего периода.</param>
/// <param name="GeneratedAt">Момент расчёта в поясе салона (ISO-8601 с offset).</param>
/// <param name="Currency">Валюта денежных значений; сейчас всегда <c>RUB</c>.</param>
/// <param name="Overview">Плитки обзора с прошлым периодом.</param>
/// <param name="Series">Плотный ряд записей и визитов по дням или неделям.</param>
/// <param name="Weekdays">Ровно семь дней недели по ISO.</param>
/// <param name="Clients">Клиентская база периода.</param>
/// <param name="Services">Топ услуг и остаток.</param>
/// <param name="Salons">Разбивка по привязанным салонам.</param>
/// <param name="Quality">Снимок рейтинга и отзывов профиля.</param>
/// <param name="Attention">Снимок незакрытых визитов, требующих внимания.</param>
public sealed record BarberStatisticsResponse(
    BarberStatisticsPeriodResponse Period,
    DateTimeOffset GeneratedAt,
    string Currency,
    BarberStatisticsOverviewResponse Overview,
    BarberStatisticsSeriesResponse Series,
    IReadOnlyList<BarberStatisticsWeekdayResponse> Weekdays,
    BarberStatisticsClientsResponse Clients,
    BarberStatisticsServicesResponse Services,
    IReadOnlyList<BarberStatisticsSalonRowResponse> Salons,
    BarberStatisticsQualityResponse Quality,
    BarberStatisticsAttentionResponse Attention);
