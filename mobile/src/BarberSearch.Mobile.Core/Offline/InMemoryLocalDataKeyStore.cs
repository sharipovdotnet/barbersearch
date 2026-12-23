namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Хранилище ключа в памяти процесса — для тестов и сценариев без платформы.
/// </summary>
/// <remarks>
/// В production не используется: ключ обязан пережить перезапуск через <c>SecureStorage</c>.
/// Класс повторяет контракт <see cref="ILocalDataKeyStore"/> без файлов и платформенных вызовов,
/// поэтому тесты миграции и сброса не трогают реальное хранилище устройства.
/// </remarks>
public sealed class InMemoryLocalDataKeyStore : ILocalDataKeyStore
{
    private readonly object _gate = new();
    private string? _keyBase64;

    /// <summary>
    /// Создаёт хранилище с необязательным начальным ключом.
    /// </summary>
    /// <param name="keyBase64">Base64-строка ключа или <c>null</c>.</param>
    public InMemoryLocalDataKeyStore(string? keyBase64 = null) => _keyBase64 = keyBase64;

    /// <inheritdoc />
    public Task<string?> TryReadAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_keyBase64);
        }
    }

    /// <inheritdoc />
    public Task SaveAsync(string keyBase64, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyBase64);
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            _keyBase64 = keyBase64;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RemoveAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            _keyBase64 = null;
        }

        return Task.CompletedTask;
    }
}
