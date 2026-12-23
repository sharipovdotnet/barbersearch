namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Движок delta-синхронизации: один прогон за раз, страницы пяти ресурсов по порядку.
/// </summary>
public interface IDeltaSync
{
    /// <summary>
    /// Выполняет прогон и ждёт завершения всех запрошенных по цепочке прогонов.
    /// </summary>
    /// <remarks>
    /// Ошибки синхронизации наружу не выходят; отмена вызывающего —
    /// <see cref="OperationCanceledException"/> — остаётся. Токен вызывающего движок не
    /// изменяет и не отменяет.
    /// </remarks>
    /// <param name="trigger">Что запросило прогон.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Итог последнего прогона.</returns>
    Task<DeltaSyncResult> SyncAsync(
        DeltaSyncTrigger trigger,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Запускает прогон в фоне; если прогон уже идёт, запрашивает ещё один после него.
    /// </summary>
    /// <remarks>
    /// Ошибки наружу не выходят: это фоновая работа по постановке, сети и таймерам.
    /// </remarks>
    /// <param name="trigger">Что запросило прогон.</param>
    void RequestSync(DeltaSyncTrigger trigger);
}
