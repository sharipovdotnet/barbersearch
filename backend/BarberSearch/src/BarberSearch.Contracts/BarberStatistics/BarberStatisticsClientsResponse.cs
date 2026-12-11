namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Клиентская база периода: уникальные клиенты, новые и повторные, гостевые визиты
/// и доля повторных.
/// </summary>
/// <remarks>
/// <para>
/// Идентичность клиента — аккаунт (<c>user_id</c>), а для записи без аккаунта — последние
/// десять цифр телефона гостя. Гость, позже заведший аккаунт, остаётся другим клиентом:
/// связать аккаунт с телефоном гостя нечем.
/// </para>
/// <para>
/// «Новый» и «повторный» считаются по визитам этого мастера (и этого салона при
/// <c>salonId</c>), а не по всей платформе: иначе клиент, никогда не приходивший к мастеру,
/// считался бы повторным. <c>new + returning = withVisit</c>. <c>guestVisits</c> — это число
/// визитов без аккаунта, а не число клиентов.
/// </para>
/// <para>
/// <c>returnRate</c> = <c>returning / withVisit</c> с тремя знаками и <c>null</c> при нулевом
/// <c>withVisit</c>. <c>previous</c> — те же пять полей за предыдущий период или <c>null</c>
/// при <c>compare=false</c>.
/// </para>
/// </remarks>
/// <param name="WithVisit">Уникальные клиенты с завершённым визитом в периоде.</param>
/// <param name="New">Из них те, у кого не было завершённого визита раньше периода.</param>
/// <param name="Returning">Из них те, у кого завершённый визит был раньше периода.</param>
/// <param name="GuestVisits">Завершённые визиты без аккаунта (визиты, а не клиенты).</param>
/// <param name="ReturnRate">Доля повторных от <c>0</c> до <c>1</c> или <c>null</c>.</param>
/// <param name="Previous">Значения предыдущего периода или <c>null</c> при <c>compare=false</c>.</param>
public sealed record BarberStatisticsClientsResponse(
    int WithVisit,
    int New,
    int Returning,
    int GuestVisits,
    decimal? ReturnRate,
    BarberStatisticsClientsValuesResponse? Previous);
