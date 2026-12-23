using System.Collections.Concurrent;
using System.Text.Json;
using BarberSearch.Mobile.Core.Api;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Тот же контракт <see cref="ILocalCache"/>, что у SQLite-хранилища, но в памяти процесса.
/// </summary>
/// <remarks>
/// Нужен тестам ViewModel'ей и <see cref="OfflineReader"/>: они проверяют логику кэширования
/// без файла и платформы, а формат JSON остаётся тем же, что у настоящего хранилища. Записи
/// живут только до конца процесса и потокобезопасны через словарь с конкурентным доступом.
/// </remarks>
public sealed class InMemoryLocalCache : ILocalCache
{
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, StoredEntry> _entries = new(StringComparer.Ordinal);

    /// <summary>
    /// Создаёт кэш в памяти.
    /// </summary>
    /// <param name="timeProvider">Часы для момента сохранения; по умолчанию системные.</param>
    public InMemoryLocalCache(TimeProvider? timeProvider = null) =>
        _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public Task<CacheEntry<T>?> ReadAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        cancellationToken.ThrowIfCancellationRequested();

        if (!_entries.TryGetValue(key, out var stored))
        {
            return Task.FromResult<CacheEntry<T>?>(null);
        }

        try
        {
            var value = JsonSerializer.Deserialize<T>(stored.Payload, ApiJson.Options);

            return Task.FromResult<CacheEntry<T>?>(new CacheEntry<T>(value!, stored.SavedAt));
        }
        catch (Exception)
        {
            // Запись не разбирается этим типом — промах, как и у SQLite-хранилища.
            return Task.FromResult<CacheEntry<T>?>(null);
        }
    }

    /// <inheritdoc />
    public Task WriteAsync<T>(string key, T value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var payload = JsonSerializer.Serialize(value, ApiJson.Options);

            _entries[key] = new StoredEntry(payload, _timeProvider.GetUtcNow());
        }
        catch (Exception)
        {
            // Сбой сериализации — запись игнорируется, как у SQLite-хранилища.
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        cancellationToken.ThrowIfCancellationRequested();

        _entries.TryRemove(key, out _);

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task ClearUserDataAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var key in _entries.Keys)
        {
            if (key.StartsWith(CacheKeys.UserPrefix, StringComparison.Ordinal))
            {
                _entries.TryRemove(key, out _);
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<int> RemoveOlderThanAsync(
        string? keyPrefix,
        TimeSpan maxAge,
        CancellationToken cancellationToken = default)
    {
        if (maxAge < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxAge),
                maxAge,
                "Возраст удаляемых записей не может быть отрицательным.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        var cutoff = _timeProvider.GetUtcNow() - maxAge;
        var removed = 0;

        foreach (var pair in _entries)
        {
            if (pair.Value.SavedAt >= cutoff)
            {
                continue;
            }

            if (keyPrefix is not null
                && !pair.Key.StartsWith(keyPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (_entries.TryRemove(pair.Key, out _))
            {
                removed++;
            }
        }

        return Task.FromResult(removed);
    }

    /// <summary>
    /// Запись в памяти: сериализованное значение и момент сохранения.
    /// </summary>
    /// <param name="Payload">JSON значения.</param>
    /// <param name="SavedAt">Момент записи в UTC.</param>
    private sealed record StoredEntry(string Payload, DateTimeOffset SavedAt);
}
