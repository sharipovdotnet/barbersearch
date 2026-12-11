namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Строка разбивки по салонам: салон, визиты и оборот в нём за период.
/// </summary>
/// <remarks>
/// <para>
/// Строки — все привязанные к мастеру салоны, при <c>salonId</c> — только запрошенный.
/// Салон без визитов остаётся строкой с нулями: это не ошибка, блок просто скрывает UI.
/// <c>turnover</c> — оборот, а не выручка.
/// </para>
/// <para>
/// Сумма строк может быть меньше <c>overview.visits</c>: визит в салоне, который позже
/// отвязали от мастера, в список не попадает. Это не ошибка и не повод дополнять список
/// искусственной строкой.
/// </para>
/// </remarks>
/// <param name="SalonId">Идентификатор салона.</param>
/// <param name="Name">Название салона.</param>
/// <param name="Visits">Завершённые визиты в этом салоне за период.</param>
/// <param name="Turnover">Оборот по этим визитам в рублях; это не выручка.</param>
public sealed record BarberStatisticsSalonRowResponse(
    Guid SalonId,
    string Name,
    int Visits,
    decimal Turnover);
