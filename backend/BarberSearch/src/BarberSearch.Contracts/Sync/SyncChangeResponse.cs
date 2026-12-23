namespace BarberSearch.Contracts.Sync;

/// <summary>
/// Одно изменение пользовательского ресурса в delta-выдаче.
/// </summary>
/// <remarks>
/// Живая строка и tombstone различаются заполненными полями: у живой заданы
/// <see cref="UpdatedAt"/> и <see cref="Data"/>, у удалённой — <see cref="DeletedAt"/>,
/// а <see cref="Data"/> = <c>null</c>. <see cref="UpdatedAt"/> и <see cref="DeletedAt"/>
/// — UTC; клиент сравнивает их как абсолютные моменты и не пересчитывает в пояс салона.
/// </remarks>
/// <param name="Id">Идентификатор сущности: для избранного — профиль барбера, для отзыва — отзыв.</param>
/// <param name="UpdatedAt">Версия живой строки (момент последнего изменения) либо <c>null</c> у tombstone.</param>
/// <param name="DeletedAt">Момент удаления у tombstone либо <c>null</c> у живой строки.</param>
/// <param name="Data">Текущее состояние строки либо <c>null</c> у tombstone.</param>
public record SyncChangeResponse<T>(
    Guid Id,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? DeletedAt,
    T? Data) where T : class;
