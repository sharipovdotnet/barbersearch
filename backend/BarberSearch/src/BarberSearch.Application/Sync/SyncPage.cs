namespace BarberSearch.Application.Sync;

/// <summary>
/// Страница изменений ресурса из репозитория: до <c>limit</c> строк плюс, возможно,
/// одна лишняя для флага «есть продолжение».
/// </summary>
/// <param name="Items">Изменения в порядке возрастания <c>(at, id)</c>.</param>
public sealed record SyncPage<T>(IReadOnlyList<SyncChange<T>> Items) where T : class;
