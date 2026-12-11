using BarberSearch.Contracts.BarberStatistics;

namespace BarberSearch.Mobile.Core.Api.Barber;

/// <summary>
/// Статистика кабинета мастера за выбранный период.
/// </summary>
/// <remarks>
/// <para>
/// Ручка <c>BarberOnly</c>: профиль мастера сервер берёт из claim'а <c>barber_profile_id</c>,
/// поэтому в пути нет идентификатора и прочитать чужую статистику нечем. <c>salonId</c>
/// зарезервирован под фильтр по салону и в v1 не передаётся вовсе — экран показывает все
/// привязанные салоны.
/// </para>
/// <para>
/// <c>X-CSRF-TOKEN</c> не отправляется: клиент ходит с Bearer-токеном, а не с cookie, и
/// antiforgery-фильтр cookie-мутаций ему не нужен. <c>X-Client-Surface</c> тоже не ставится:
/// этот заголовок помечает собственные действия клиента, чтобы сервер не дублировал их push'ем,
/// а чтение статистики действием не является.
/// </para>
/// <para>
/// Секция <c>series</c> в ответе есть, но мобильный интерфейс её не читает: вместо линии по
/// дням экран показывает семь столбцов по дням недели, которые отвечают на вопрос «когда у
/// меня пусто». Секция остаётся в контракте ради веба.
/// </para>
/// </remarks>
public interface IBarberStatisticsApi
{
    /// <summary>
    /// Читает статистику текущего мастера за период.
    /// </summary>
    /// <remarks>
    /// <paramref name="from"/> и <paramref name="to"/> — локальные календарные дни салона,
    /// обе границы включены. Порядок дат и длину периода (не больше 366 дней) проверяет
    /// сервер и отвечает <c>400 barber.statistics.period</c>; клиент эту проверку не
    /// дублирует, чтобы не расходиться с серверным правилом. <paramref name="compare"/>
    /// включает расчёт предыдущего периода: при <c>false</c> все секции <c>previous</c>
    /// в ответе равны <c>null</c>.
    /// </remarks>
    /// <param name="from">Первый день периода включительно.</param>
    /// <param name="toDate">Последний день периода включительно.</param>
    /// <param name="compare">Считать ли предыдущий период для сравнения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>
    /// Агрегированная статистика: период, обзор с прошлым периодом, дни недели, клиенты,
    /// услуги, салоны, качество профиля и «требуют внимания».
    /// </returns>
    /// <exception cref="BarberSearchApiException">API ответил ошибкой.</exception>
    Task<BarberStatisticsResponse> GetAsync(
        DateOnly from,
        DateOnly toDate,
        bool compare,
        CancellationToken cancellationToken = default);
}
