namespace BarberSearch.Application.Sync;

/// <summary>
/// Одно изменение ресурса до сборки публичной страницы: живая строка или tombstone.
/// </summary>
/// <param name="Id">Идентификатор сущности.</param>
/// <param name="At">Момент строки: <c>updated_at</c> живой строки или <c>deleted_at</c> tombstone.</param>
/// <param name="IsDeleted">Tombstone ли это.</param>
/// <param name="Data">Данные живой строки либо <c>null</c> у tombstone.</param>
public sealed record SyncChange<T>(
    Guid Id,
    DateTimeOffset At,
    bool IsDeleted,
    T? Data) where T : class;
