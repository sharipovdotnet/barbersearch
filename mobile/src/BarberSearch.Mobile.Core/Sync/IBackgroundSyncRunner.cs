namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Фоновый прогон синхронизации средствами ОС.
/// </summary>
/// <remarks>
/// Единственная точка входа фонового воркера в Core: раннер читает сессию без участия
/// пользователя, отправляет очередь, принимает delta и возвращает краткий итог, по которому
/// платформа решает, просить ли повтор. Таймеры, UI и подписки раннеру не принадлежат:
/// безопасно вызывать его из фонового потока, когда приложения нет на экране.
/// </remarks>
public interface IBackgroundSyncRunner
{
    /// <summary>
    /// Выполняет один фоновый цикл outbox, затем delta.
    /// </summary>
    /// <param name="reason">
    /// Причина фонового запуска; влияет только на журнал и не меняет порядок работы.
    /// </param>
    /// <param name="cancellationToken">Токен отмены фоновой работы.</param>
    /// <returns>Итог прогона для платформенного воркера.</returns>
    Task<BackgroundSyncOutcome> RunAsync(
        BackgroundSyncReason reason,
        CancellationToken cancellationToken = default);
}
