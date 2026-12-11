namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Строка топа услуг: услуга прайса мастера, её название, визиты и оборот.
/// </summary>
/// <remarks>
/// <c>barberServiceId</c> — идентификатор строки прайса мастера (<c>barber_services.id</c>),
/// а не услуги справочника. Название берётся из справочника текущим: снимка названия
/// в брони нет, поэтому переименование услуги меняет и исторические строки.
/// <c>turnover</c> — оборот по этим визитам; это не выручка.
/// </remarks>
/// <param name="BarberServiceId">Идентификатор услуги в прайсе мастера.</param>
/// <param name="Name">Название услуги из справочника.</param>
/// <param name="Visits">Завершённые визиты по этой услуге в периоде.</param>
/// <param name="Turnover">Оборот по этим визитам в рублях; это не выручка.</param>
public sealed record BarberStatisticsServiceRowResponse(
    Guid BarberServiceId,
    string Name,
    int Visits,
    decimal Turnover);
