namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Те же пять полей клиентской базы за предыдущий период, без вложенного <c>previous</c>.
/// </summary>
/// <remarks>
/// Отдельный тип по той же причине, что и у обзора: у прошлого периода нет своего
/// прошлого. Набор полей обязан быть полным: фронтенд принимает <c>previous</c> либо
/// <c>null</c>, но не частичный объект. «Новый» и «повторный» считаются относительно
/// начала предыдущего периода, а не текущего.
/// </remarks>
/// <param name="WithVisit">Уникальные клиенты предыдущего периода.</param>
/// <param name="New">Из них те, у кого не было завершённого визита раньше предыдущего периода.</param>
/// <param name="Returning">Из них те, у кого визит был раньше предыдущего периода.</param>
/// <param name="GuestVisits">Завершённые визиты без аккаунта в предыдущем периоде.</param>
/// <param name="ReturnRate">Доля повторных предыдущего периода от <c>0</c> до <c>1</c> или <c>null</c>.</param>
public sealed record BarberStatisticsClientsValuesResponse(
    int WithVisit,
    int New,
    int Returning,
    int GuestVisits,
    decimal? ReturnRate);
