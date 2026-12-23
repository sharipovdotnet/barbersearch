namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Одно изменение канонического слоя из страницы delta: живая строка или tombstone.
/// </summary>
/// <remarks>
/// <see cref="PayloadJson"/> — уже сериализованный сервером JSON, хранилище его не
/// разбирает и не переписывает, чтобы круговой путь не менял контракт. У tombstone
/// payload отсутствует, <see cref="IsDeleted"/> истинно, а <see cref="DeletedAt"/>
/// заполнен; у живой строки заполнен <see cref="UpdatedAt"/> и пуст <see cref="DeletedAt"/>.
/// </remarks>
/// <param name="Id">Идентификатор сущности на сервере.</param>
/// <param name="UpdatedAt">Версия живой строки (UTC) либо <c>null</c>.</param>
/// <param name="DeletedAt">Момент удаления (UTC) либо <c>null</c>.</param>
/// <param name="IsDeleted"><c>true</c> для tombstone.</param>
/// <param name="PayloadJson">JSON строки для живого изменения либо <c>null</c>.</param>
public sealed record SyncEntityChange(
    Guid Id,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? DeletedAt,
    bool IsDeleted,
    string? PayloadJson);
