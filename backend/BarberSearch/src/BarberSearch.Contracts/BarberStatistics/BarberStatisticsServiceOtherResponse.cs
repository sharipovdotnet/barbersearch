namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Остаток услуг, не попавший в топ: визиты и оборот.
/// </summary>
/// <remarks>
/// Считается вычитанием строк топа из итогов периода, каждое слагаемое обрезано снизу нулём,
/// поэтому округление и визиты без строки прайса не уводят остаток в минус. <c>turnover</c> —
/// оборот, а не выручка. Объект присутствует, только когда остаток непустой; при нулевых
/// визитах родительское поле <c>other</c> равно <c>null</c>.
/// </remarks>
/// <param name="Visits">Завершённые визиты, не вошедшие в строки топа.</param>
/// <param name="Turnover">Оборот по этим визитам в рублях; это не выручка.</param>
public sealed record BarberStatisticsServiceOtherResponse(
    int Visits,
    decimal Turnover);
