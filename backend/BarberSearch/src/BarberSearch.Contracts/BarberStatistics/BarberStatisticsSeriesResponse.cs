namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Ряд динамики: гранулярность и плотные точки по возрастанию даты.
/// </summary>
/// <remarks>
/// <para>
/// <c>granularity</c> — строго <c>"day"</c> или <c>"week"</c>: день при периоде до 92 дней
/// включительно, иначе ISO-недели. Ряд плотный: пустые дни и недели присутствуют нулями,
/// дубликатов дат нет. При <c>"day"</c> длина ряда равна <c>period.days</c>.
/// </para>
/// <para>
/// В недельном ряду <c>date</c> — понедельник ISO-недели, пересекающей период, поэтому
/// первая точка может быть раньше <c>period.from</c>: неполная неделя считается только
/// по дням периода.
/// </para>
/// </remarks>
/// <param name="Granularity">Шаг ряда: <c>"day"</c> или <c>"week"</c>.</param>
/// <param name="Points">Точки ряда по возрастанию даты, без пропусков.</param>
public sealed record BarberStatisticsSeriesResponse(
    string Granularity,
    IReadOnlyList<BarberStatisticsSeriesPointResponse> Points);
