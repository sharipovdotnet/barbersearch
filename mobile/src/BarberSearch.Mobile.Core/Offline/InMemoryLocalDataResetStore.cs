namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Флаг сброса в памяти процесса — для тестов.
/// </summary>
public sealed class InMemoryLocalDataResetStore : ILocalDataResetStore
{
    private int _pending;

    /// <summary>
    /// Создаёт хранилище с необязательным установленным флагом.
    /// </summary>
    /// <param name="pending">Начальное значение флага.</param>
    public InMemoryLocalDataResetStore(bool pending = false) =>
        _pending = pending ? 1 : 0;

    /// <summary>
    /// Текущее значение флага.
    /// </summary>
    public bool IsPending => Volatile.Read(ref _pending) == 1;

    /// <inheritdoc />
    public Task<bool> IsResetPendingAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        return Task.FromResult(IsPending);
    }

    /// <inheritdoc />
    public Task SetResetPendingAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Exchange(ref _pending, 1);

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task ClearResetPendingAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Exchange(ref _pending, 0);

        return Task.CompletedTask;
    }
}
