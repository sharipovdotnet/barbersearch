using BarberSearch.Mobile.Core.Offline;
using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Инициализатор запускает единую подготовку фабрики: флаг сброса применяется до открытия,
/// сбой удаления оставляет флаг, успешный сброс создаёт новую установку и не трогает сессию.
/// </summary>
public sealed class LocalDataInitializerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly LocalDatabaseKey OldKey = KeyFromBytes(0);

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "klipp-initializer-" + Guid.NewGuid().ToString("N"));

    public LocalDataInitializerTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public async Task InitializeAsync_NoReset_KeepsEncryptedDatabaseAndKey()
    {
        await CreateEncryptedCacheAsync(OldKey);

        var paths = new LocalDataPaths(_directory);
        var keyStore = new InMemoryLocalDataKeyStore(OldKey.KeyBase64);
        var resetStore = new InMemoryLocalDataResetStore();
        var reset = new LocalDataResetService(paths, keyStore, resetStore);
        using var factory = new SqliteConnectionFactory(
            paths,
            new LocalDatabaseKeyProvider(paths, keyStore),
            new FixedTimeProvider(Now),
            reset);
        var initializer = new LocalDataInitializer(factory);

        var state = await initializer.InitializeAsync();

        Assert.Equal(LocalDataState.Ready, state);
        Assert.Equal(LocalDataState.Ready, initializer.State);
        Assert.True(File.Exists(paths.Cache));
        Assert.Equal(OldKey.KeyBase64, await keyStore.TryReadAsync());
        Assert.False(resetStore.IsPending);
    }

    [Fact]
    public async Task InitializeAsync_ResetPending_DeletesDatabasesAndKeyBeforePrepare()
    {
        await CreateEncryptedCacheAsync(OldKey);
        var sessionFile = Path.Combine(_directory, "session.json");
        await File.WriteAllTextAsync(sessionFile, "{\"session\":true}");

        var paths = new LocalDataPaths(_directory);
        var keyStore = new InMemoryLocalDataKeyStore(OldKey.KeyBase64);
        var resetStore = new InMemoryLocalDataResetStore(pending: true);
        var reset = new LocalDataResetService(paths, keyStore, resetStore);
        using var factory = new SqliteConnectionFactory(
            paths,
            new LocalDatabaseKeyProvider(paths, keyStore),
            new FixedTimeProvider(Now),
            reset);
        var initializer = new LocalDataInitializer(factory);

        var state = await initializer.InitializeAsync();

        Assert.Equal(LocalDataState.Ready, state);
        Assert.False(resetStore.IsPending);
        Assert.False(File.Exists(paths.Cache));
        Assert.True(File.Exists(sessionFile));

        var newKey = await keyStore.TryReadAsync();

        Assert.NotNull(newKey);
        Assert.NotEqual(OldKey.KeyBase64, newKey);
    }

    [Fact]
    public async Task InitializeAsync_ResetDeletionFails_StaysResetPendingAndRetries()
    {
        await CreateEncryptedCacheAsync(OldKey);

        var paths = new LocalDataPaths(_directory);
        var keyStore = new ToggleKeyStore(OldKey.KeyBase64) { FailRemove = true };
        var resetStore = new InMemoryLocalDataResetStore(pending: true);
        var reset = new LocalDataResetService(paths, keyStore, resetStore);
        using var factory = new SqliteConnectionFactory(
            paths,
            new LocalDatabaseKeyProvider(paths, keyStore),
            new FixedTimeProvider(Now),
            reset);
        var initializer = new LocalDataInitializer(factory);

        var first = await initializer.InitializeAsync();

        Assert.Equal(LocalDataState.ResetPending, first);
        Assert.True(resetStore.IsPending);
        Assert.False(File.Exists(paths.Cache));

        keyStore.FailRemove = false;

        var second = await initializer.InitializeAsync();

        Assert.Equal(LocalDataState.Ready, second);
        Assert.False(resetStore.IsPending);

        var newKey = await keyStore.TryReadAsync();

        Assert.NotNull(newKey);
        Assert.NotEqual(OldKey.KeyBase64, newKey);
    }

    [Fact]
    public async Task InitializeAsync_PlaintextDatabase_MigratesToReady()
    {
        var paths = new LocalDataPaths(_directory);
        await ExecutePlaintextAsync(
            paths.Cache,
            """
            CREATE TABLE cache_entry (
                key TEXT NOT NULL PRIMARY KEY,
                payload TEXT NOT NULL,
                saved_at TEXT NOT NULL
            );
            INSERT INTO cache_entry (key, payload, saved_at)
            VALUES ('public:sample', 'value', '2026-12-01T10:00:00.0000000+00:00');
            """);

        var keyStore = new InMemoryLocalDataKeyStore();
        var resetStore = new InMemoryLocalDataResetStore();
        var reset = new LocalDataResetService(paths, keyStore, resetStore);
        using var factory = new SqliteConnectionFactory(
            paths,
            new LocalDatabaseKeyProvider(paths, keyStore),
            new FixedTimeProvider(Now),
            reset);
        var initializer = new LocalDataInitializer(factory);

        var state = await initializer.InitializeAsync();

        Assert.Equal(LocalDataState.Ready, state);
        Assert.NotNull(await keyStore.TryReadAsync());
        Assert.NotEqual(
            "SQLite format 3\0",
            System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(paths.Cache).Take(16).ToArray()));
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

    private async Task CreateEncryptedCacheAsync(LocalDatabaseKey key)
    {
        using var factory = new SqliteConnectionFactory(
            _directory,
            key,
            new FixedTimeProvider(Now));

        await using var connection = await factory.OpenAsync(LocalDatabase.Cache);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "CREATE TABLE cache_entry (key TEXT NOT NULL PRIMARY KEY, payload TEXT NOT NULL, saved_at TEXT NOT NULL);";
        await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecutePlaintextAsync(string path, string sql)
    {
        SqlCipherInitializer.EnsureInitialized();

        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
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
