using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.BarberStatistics;

namespace BarberSearch.Application.BarberStatistics.GetBarberStatistics;

/// <summary>
/// Запрос статистики мастера за период.
/// </summary>
/// <remarks>
/// <para>
/// Даты приходят строками, а не <see cref="DateOnly"/>: так обработчик сам отвечает кодом
/// <c>barber.statistics.period</c> и на отсутствующую дату, и на кривой формат, вместо
/// автоматического <c>400</c> привязки модели с чужим текстом. Формат — <c>yyyy-MM-dd</c>,
/// обе даты обязательны.
/// </para>
/// <para>
/// Идентификатора профиля в запросе нет: мастер берётся из claim'а <c>barber_profile_id</c>
/// текущей сессии, поэтому чужую статистику запросить нечем. <c>salonId</c> — необязательный
/// фильтр: он сужает агрегаты по броням, а снимки профиля (<c>quality</c> и <c>attention</c>)
/// не трогает.
/// </para>
/// </remarks>
/// <param name="From">Первый день периода включительно в формате <c>yyyy-MM-dd</c>.</param>
/// <param name="To">Последний день периода включительно в формате <c>yyyy-MM-dd</c>.</param>
/// <param name="Compare">Сравнивать ли с предыдущим периодом той же длины.</param>
/// <param name="SalonId">Салон для сужения агрегатов или <c>null</c> для всех салонов мастера.</param>
public sealed record GetBarberStatisticsQuery(
    string? From,
    string? To,
    bool Compare,
    string? SalonId) : IQuery<BarberStatisticsResponse>;
