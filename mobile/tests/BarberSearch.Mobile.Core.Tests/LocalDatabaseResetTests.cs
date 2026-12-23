using BarberSearch.Mobile.Core.Offline;
using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Отложенный сброс: подтверждение только ставит флаг, следующий старт удаляет три базы, их
/// sidecar-файлы, временные файлы и ключ, но не сессию; обычная очистка сессии ключ не трогает.
/// </summary>
public sealed class LocalDatabaseResetTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly LocalDatabaseKey OldKey = KeyFromBytes(0);

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "klipp-local-reset-" + Guid.NewGuid().ToString("N"));

    public LocalDatabaseResetTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public async Task RequestAsync_FlagSet_DoesNotDeleteUntilNextStart()
    {
        await CreateEncryptedCacheAsync();
        var paths = new LocalDataPaths(_directory);
        var keyStore = new InMemoryLocalDataKeyStore(OldKey.KeyBase64);
        var resetStore = new InMemoryLocalDataResetStore();
        var reset = new LocalDataResetService(paths, keyStore, resetStore);

        await reset.RequestAsync();

        Assert.True(await reset.IsPendingAsync());
        Assert.True(resetStore.IsPending);
        Assert.True(File.Exists(paths.Cache));
        Assert.Equal(OldKey.KeyBase64, await keyStore.TryReadAsync());
    }

    [Fact]
    public async Task ApplyPendingAsync_NoFlag_DoesNotDeleteAnything()
    {
        await CreateEncryptedCacheAsync();
        var paths = new LocalDataPaths(_directory);
        var keyStore = new InMemoryLocalDataKeyStore(OldKey.KeyBase64);
        var reset = new LocalDataResetService(
            paths,
            keyStore,
            new InMemoryLocalDataResetStore());

        Assert.True(await reset.ApplyPendingAsync());

        Assert.True(File.Exists(paths.Cache));
        Assert.Equal(OldKey.KeyBase64, await keyStore.TryReadAsync());
    }

    [Fact]
    public async Task ApplyPendingAsync_FlagSet_DeletesDatabasesSidecarsTempAndKeyButNotSession()
    {
        await CreateEncryptedCacheAsync();

        var paths = new LocalDataPaths(_directory);
        var sessionFile = Path.Combine(_directory, "session.json");
        await File.WriteAllTextAsync(sessionFile, "{\"session\":true}");
        await WriteSidecarsAndTemporaryFilesAsync(paths);

        var keyStore = new InMemoryLocalDataKeyStore(OldKey.KeyBase64);
        var resetStore = new InMemoryLocalDataResetStore(pending: true);
        var reset = new LocalDataResetService(paths, keyStore, resetStore);

        Assert.True(await reset.ApplyPendingAsync());

        Assert.False(await reset.IsPendingAsync());
        Assert.Null(await keyStore.TryReadAsync());
        Assert.True(File.Exists(sessionFile));

        foreach (var database in LocalDataPaths.Databases)
        {
            var path = paths.For(database);

            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + "-wal"));
            Assert.False(File.Exists(path + "-shm"));
            Assert.False(File.Exists(path + "-journal"));
            Assert.False(File.Exists(path + ".migrating"));
            Assert.False(File.Exists(path + ".migrating-wal"));
            Assert.False(File.Exists(path + ".migrating-shm"));
            Assert.False(File.Exists(path + ".migrating-journal"));
        }
    }

    [Fact]
    public async Task ApplyPendingAsync_KeyRemovalFails_KeepsFlagAndRetries()
    {
        await CreateEncryptedCacheAsync();

        var paths = new LocalDataPaths(_directory);
        var keyStore = new ToggleKeyStore(OldKey.KeyBase64) { FailRemove = true };
        var resetStore = new InMemoryLocalDataResetStore(pending: true);
        var reset = new LocalDataResetService(paths, keyStore, resetStore);

        Assert.False(await reset.ApplyPendingAsync());
        Assert.True(await reset.IsPendingAsync());
        Assert.False(File.Exists(paths.Cache));

        keyStore.FailRemove = false;

        Assert.True(await reset.ApplyPendingAsync());
        Assert.False(await reset.IsPendingAsync());
        Assert.Null(await keyStore.TryReadAsync());
    }

    [Fact]
    public async Task SessionCacheCleaner_ClearsUserCache_KeepsKeyAndDatabase()
    {
        var paths = new LocalDataPaths(_directory);
        var keyStore = new InMemoryLocalDataKeyStore(OldKey.KeyBase64);
        using var factory = new SqliteConnectionFactory(
            paths,
            new LocalDatabaseKeyProvider(paths, keyStore),
            new FixedTimeProvider(Now));
        var cache = new SqliteLocalCache(factory, new FixedTimeProvider(Now));

        await cache.WriteAsync("user:me", "user-value");
        await cache.WriteAsync("public:keep", "public-value");

        await new SessionCacheCleaner(cache).ClearAsync();

        Assert.Null(await cache.ReadAsync<string>("user:me"));
        Assert.NotNull(await cache.ReadAsync<string>("public:keep"));
        Assert.True(File.Exists(paths.Cache));
        Assert.Equal(OldKey.KeyBase64, await keyStore.TryReadAsync());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Временный файл мог остаться занятым; уборка не должна ронять тест.
        }
        catch (UnauthorizedAccessException)
        {
            // То же для прав на удаление временного файла.
        }
    }

    private async Task CreateEncryptedCacheAsync()
    {
        using var factory = new SqliteConnectionFactory(
            _directory,
            OldKey,
            new FixedTimeProvider(Now));

        await using var connection = await factory.OpenAsync(LocalDatabase.Cache);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "CREATE TABLE cache_entry (key TEXT NOT NULL PRIMARY KEY, payload TEXT NOT NULL, saved_at TEXT NOT NULL);";
        await command.ExecuteNonQueryAsync();
    }

    private static async Task WriteSidecarsAndTemporaryFilesAsync(LocalDataPaths paths)
    {
        string[] files =
        [
            paths.Cache + "-wal",
            paths.Cache + "-shm",
            paths.Cache + "-journal",
            paths.Cache + ".migrating",
            paths.Cache + ".migrating-wal",
            paths.Cache + ".migrating-shm",
            paths.Outbox + "-wal",
            paths.Sync + ".migrating-journal",
        ];

        foreach (var file in files)
        {
            await File.WriteAllTextAsync(file, "temporary");
        }
    }

    private static LocalDatabaseKey KeyFromBytes(byte start)
    {
        var bytes = Enumerable.Range(start, 32).Select(index => (byte)index).ToArray();

        return new LocalDatabaseKey(Convert.ToBase64String(bytes), bytes);
    }

    private sealed class ToggleKeyStore(string? initialKeyBase64) : ILocalDataKeyStore
    {
        private readonly InMemoryLocalDataKeyStore _inner = new(initialKeyBase64);

        public bool FailRemove { get; set; }

        public Task<string?> TryReadAsync(CancellationToken ct = default) =>
            _inner.TryReadAsync(ct);

        public Task SaveAsync(string keyBase64, CancellationToken ct = default) =>
            _inner.SaveAsync(keyBase64, ct);

        public Task RemoveAsync(CancellationToken ct = default) =>
            FailRemove
                ? Task.FromException(new InvalidOperationException("remove failed"))
                : _inner.RemoveAsync(ct);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
