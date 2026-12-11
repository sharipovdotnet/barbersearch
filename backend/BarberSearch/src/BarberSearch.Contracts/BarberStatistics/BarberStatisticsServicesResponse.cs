namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Услуги периода: топ строк и остаток, который в топ не попал.
/// </summary>
/// <remarks>
/// <para>
/// <c>rows</c> — до пяти услуг, отсортированных по визитам по убыванию, затем по обороту,
/// названию и идентификатору. Неактивные строки прайса остаются: на них есть исторические
/// визиты, поэтому из выдачи они не исчезают.
/// </para>
/// <para>
/// <c>other</c> — итоги периода минус сумма строк, каждое слагаемое не меньше нуля; сюда же
/// попадают визиты без строки прайса, которых в <c>rows</c> нет. <c>other</c> равен
/// <c>null</c>, когда строки покрыли все услуги и остаток пуст. Сверка
/// «сумма строк плюс <c>other</c> = итоги обзора» держится всегда.
/// </para>
/// </remarks>
/// <param name="Rows">Топ услуг периода; не больше пяти строк.</param>
/// <param name="Other">Остаток услуг или <c>null</c>, если строки покрыли всё.</param>
public sealed record BarberStatisticsServicesResponse(
    IReadOnlyList<BarberStatisticsServiceRowResponse> Rows,
    BarberStatisticsServiceOtherResponse? Other);
