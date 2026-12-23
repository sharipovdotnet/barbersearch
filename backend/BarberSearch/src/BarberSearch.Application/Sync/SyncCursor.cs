namespace BarberSearch.Application.Sync;

/// <summary>
/// Разобранный курсор delta-выдачи: позиция <c>(at, id)</c> последней отданной строки.
/// </summary>
/// <remarks>
/// Клиент курсор не разбирает; сервер сверяет владельца, ресурс и эпоху. Позиция
/// сравнивается лексикографически по абсолютному моменту UTC, затем по идентификатору.
/// </remarks>
/// <param name="UserId">Владелец, для которого выдан курсор.</param>
/// <param name="Resource">Имя ресурса delta.</param>
/// <param name="At">Момент последней строки: <c>updated_at</c> живой строки или <c>deleted_at</c> tombstone.</param>
/// <param name="Id">Идентификатор последней строки.</param>
public sealed record SyncCursor(
    Guid UserId,
    string Resource,
    DateTimeOffset At,
    Guid Id);
