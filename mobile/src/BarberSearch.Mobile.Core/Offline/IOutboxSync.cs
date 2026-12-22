namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Движок отправки очереди: один прогон за раз, запросы по одной операции.
/// </summary>
public interface IOutboxSync
{
    /// <summary>
    /// Выполняет прогон и ждёт завершения всех запрошенных по цепочке прогонов.
    /// </summary>
    /// <remarks>
    /// Ошибки синхронизации наружу не выходят; отмена вызывающего —
    /// <see cref="OperationCanceledException"/> — остаётся.
    /// </remarks>
    /// <param name="trigger">Что запросило прогон.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Итог последнего прогона.</returns>
    Task<OutboxSyncResult> SyncAsync(
        OutboxSyncTrigger trigger,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Запускает прогон в фоне; если прогон уже идёт, запрашивает ещё один после него.
    /// </summary>
    /// <remarks>
    /// Ошибки наружу не выходят: это фоновая работа по постановке, сети и таймерам.
    /// </remarks>
    /// <param name="trigger">Что запросило прогон.</param>
    void RequestSync(OutboxSyncTrigger trigger);
}
