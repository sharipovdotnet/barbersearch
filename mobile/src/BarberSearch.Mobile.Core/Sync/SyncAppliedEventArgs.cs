namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Событие канонического слоя: какой ресурс изменился и как.
/// </summary>
/// <remarks>
/// <see cref="ChangedEntityIds"/> заполнен только для инкрементальной синхронизации; после
/// полной замены список пуст, и экран перечитывает ресурс целиком. Событие не означает
/// подтверждения outbox: канонический слой и очередь независимы, а pending-операция экрана
/// накладывается поверх серверных данных при перечитывании.
/// </remarks>
public sealed class SyncAppliedEventArgs : EventArgs
{
    /// <summary>
    /// Создаёт событие применённых изменений.
    /// </summary>
    /// <param name="resource">Ресурс, который был обработан.</param>
    /// <param name="changedEntityIds">
    /// Идентификаторы изменённых сущностей либо пустой список после полной замены.
    /// </param>
    /// <param name="isFullSync">Была ли обработка полной синхронизацией.</param>
    /// <param name="resetOccurred">
    /// Была ли синхронизация перезапущена из-за сброса курсора или невалидного курсора.
    /// </param>
    public SyncAppliedEventArgs(
        SyncResource resource,
        IReadOnlyList<Guid> changedEntityIds,
        bool isFullSync,
        bool resetOccurred)
    {
        ArgumentNullException.ThrowIfNull(changedEntityIds);

        Resource = resource;
        ChangedEntityIds = [.. changedEntityIds];
        IsFullSync = isFullSync;
        ResetOccurred = resetOccurred;
    }

    /// <summary>
    /// Ресурс, который был обработан.
    /// </summary>
    public SyncResource Resource { get; }

    /// <summary>
    /// Идентификаторы изменённых сущностей; пусто после полной замены.
    /// </summary>
    /// <remarks>
    /// Копия списка: подписчик не может изменить переданные данные и повлиять на других
    /// подписчиков этого же события.
    /// </remarks>
    public IReadOnlyList<Guid> ChangedEntityIds { get; }

    /// <summary>
    /// Была ли обработка полной синхронизацией, а не инкрементом.
    /// </summary>
    public bool IsFullSync { get; }

    /// <summary>
    /// Был ли прогон перезапущен из-за сброса курсора.
    /// </summary>
    public bool ResetOccurred { get; }
}
