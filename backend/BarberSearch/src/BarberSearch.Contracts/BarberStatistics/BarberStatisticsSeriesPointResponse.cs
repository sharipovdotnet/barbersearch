namespace BarberSearch.Contracts.BarberStatistics;

/// <summary>
/// Одна точка ряда динамики: дата бакета, созданные и завершённые визиты.
/// </summary>
/// <remarks>
/// <c>date</c> — локальный календарный день при <c>granularity = "day"</c> либо понедельник
/// ISO-недели при <c>"week"</c>. В дневном ряду <c>created</c> считается по <c>created_at</c>,
/// <c>completed</c> — по началу визита; недельный бакет суммирует дни своей ISO-недели,
/// попавшие в период. Оба счётчика неотрицательны, нули допустимы.
/// </remarks>
/// <param name="Date">Дата бакета: локальный день или понедельник ISO-недели.</param>
/// <param name="Created">Брони, созданные в бакете, любого статуса.</param>
/// <param name="Completed">Завершённые визиты с началом в бакете.</param>
public sealed record BarberStatisticsSeriesPointResponse(
    DateOnly Date,
    int Created,
    int Completed);
