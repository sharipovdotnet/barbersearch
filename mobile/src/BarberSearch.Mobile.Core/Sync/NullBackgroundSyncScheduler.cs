namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Планировщик-заглушка: ничего не планирует и всегда успешно завершается.
/// </summary>
/// <remarks>
/// Нужен, чтобы Core и тесты собирались и работали до подключения платформенных блоков
/// Android/iOS, а также на платформах без фоновых механизмов. Он ничего не логирует и не
/// держит состояния, поэтому безопасен для любых вызовов.
/// </remarks>
public sealed class NullBackgroundSyncScheduler : IBackgroundSyncScheduler
{
    /// <inheritdoc />
    public Task EnsurePeriodicAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task RequestImmediateAsync(
        BackgroundSyncReason reason,
        CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task CancelAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
