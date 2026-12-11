namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Те же шесть плиток обзора за предыдущий период, без вложенного <c>previous</c>.
/// </summary>
/// <remarks>
/// Отдельный тип, а не переиспользование <see cref="BarberStatisticsOverviewResponse"/>:
/// у прошлого периода нет своего прошлого, и рекурсивное поле только запутало бы форму
/// ответа. Набор полей обязан быть полным: фронтенд принимает <c>previous</c> либо
/// <c>null</c>, но не частичный объект.
/// </remarks>
/// <param name="Visits">Завершённые визиты предыдущего периода.</param>
/// <param name="Turnover">Оборот предыдущего периода в рублях; это не выручка.</param>
/// <param name="AverageCheck">Оборот на визит предыдущего периода или <c>null</c>.</param>
/// <param name="BookingsCreated">Созданные в предыдущем периоде брони любого статуса.</param>
/// <param name="Cancellations">Отменённые визиты предыдущего периода.</param>
/// <param name="NoShow">Неявки предыдущего периода: число, знаменатель и доля.</param>
public sealed record BarberStatisticsOverviewValuesResponse(
    int Visits,
    decimal Turnover,
    decimal? AverageCheck,
    int BookingsCreated,
    int Cancellations,
    BarberStatisticsNoShowResponse NoShow);
