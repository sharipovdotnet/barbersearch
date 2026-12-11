namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// «Требуют внимания»: незакрытые визиты и начало самого раннего из них.
/// </summary>
/// <remarks>
/// <para>
/// Снимок профиля на момент расчёта, а не срез периода: от дат запроса он не зависит,
/// поэтому прошлого значения у него нет и при <c>compare=false</c> он не меняется.
/// В снимок попадают активные брони (<c>Pending</c> и <c>Confirmed</c>), начало которых
/// уже прошло, но не раньше чем 90 дней назад.
/// </para>
/// <para>
/// Это снимок профиля, поэтому при <c>salonId</c> он не сужается по салону.
/// <c>oldestStartAt</c> равен <c>null</c>, когда незакрытых визитов нет.
/// </para>
/// </remarks>
/// <param name="UnclosedVisits">Число активных визитов с началом в прошлом.</param>
/// <param name="OldestStartAt">Начало самого раннего незакрытого визита или <c>null</c>, если таких нет.</param>
public sealed record BarberStatisticsAttentionResponse(
    int UnclosedVisits,
    DateTimeOffset? OldestStartAt);
