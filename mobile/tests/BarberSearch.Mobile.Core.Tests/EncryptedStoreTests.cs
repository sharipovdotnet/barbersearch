using System.Globalization;
using System.Text;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Три хранилища, открытые через фабрику, сохраняют прежнее поведение и пишут только
/// зашифрованные файлы.
/// </summary>
public sealed class EncryptedStoreTests : IDisposable
{
    private static readonly Guid OwnerId = Guid.Parse("f1000000-0000-4000-8000-000000000001");
    private static readonly Guid BarberId = Guid.Parse("f1000000-0000-4000-8000-0000000000b1");
    private static readonly Guid EntityId = Guid.Parse("f1000000-0000-4000-8000-0000000000d1");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly LocalDatabaseKey TestKey = KeyFromBytes(0);

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "klipp-encrypted-stores-" + Guid.NewGuid().ToString("N"));

    public EncryptedStoreTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public async Task LocalCache_WithFactory_RoundTripsAndFileIsEncrypted()
    {
        using var factory = CreateFactory();
        var cache = new SqliteLocalCache(factory, new FixedTimeProvider(Now));

        await cache.WriteAsync("public:sample", "value");

        var entry = await cache.ReadAsync<string>("public:sample");

        Assert.NotNull(entry);
        Assert.Equal("value", entry!.Value);
        Assert.False(LooksLikePlaintextSqlite(new LocalDataPaths(_directory).Cache));
    }

    [Fact]
    public async Task OutboxStore_WithFactory_PersistsQueueAndSchemaVersionThree()
    {
        using var factory = CreateFactory();
        var store = new SqliteOutboxStore(factory, new FixedTimeProvider(Now));
        var request = new OutboxEnqueueRequest(
            OutboxOperationKind.FavoriteSet,
            OutboxEntityKeys.Barber(BarberId),
            "{}",
            "key-1");

        var enqueued = await store.EnqueueAsync(OwnerId, request, Now);

        var loaded = Assert.Single(await store.GetOperationsAsync(OwnerId));

        Assert.Equal(enqueued.Id, loaded.Id);
        Assert.Equal("key-1", loaded.IdempotencyKey);
        Assert.False(LooksLikePlaintextSqlite(new LocalDataPaths(_directory).Outbox));

        await using var connection = await factory.OpenAsync(LocalDatabase.Outbox);

        Assert.Equal(
            "3",
            await ScalarStringAsync(
                connection,
                "SELECT value FROM outbox_meta WHERE key = 'schema_version';"));
    }

    [Fact]
    public async Task SyncStore_WithFactory_PersistsCursorAndSchemaVersionOne()
    {
        using var factory = CreateFactory();
        var store = new SqliteSyncStore(factory, new FixedTimeProvider(Now));
        var generation = await store.BeginFullSyncAsync(OwnerId, SyncResource.Favorites);

        await store.ApplyFullPageAsync(
            OwnerId,
            SyncResource.Favorites,
            generation,
            "full-cursor",
            [
                new SyncEntityChange(
                    EntityId,
                    Now,
                    DeletedAt: null,
                    IsDeleted: false,
                    PayloadJson: "{}"),
            ]);
        await store.CompleteFullSyncAsync(
            OwnerId,
            SyncResource.Favorites,
            generation,
            "cursor-1");

        var state = await store.GetStateAsync(OwnerId, SyncResource.Favorites);

        Assert.Equal("cursor-1", state.Cursor);
        Assert.Equal(generation, state.Generation);
        Assert.False(LooksLikePlaintextSqlite(new LocalDataPaths(_directory).Sync));

        await using var connection = await factory.OpenAsync(LocalDatabase.Sync);

        Assert.Equal(
            "1",
            await ScalarStringAsync(
                connection,
                "SELECT value FROM sync_meta WHERE key = 'schema_version';"));
    }

    [Fact]
    public async Task OpenAsync_KeyStoreUnavailable_CreatesNoPlaintextDatabase()
    {
        var paths = new LocalDataPaths(_directory);
        using var factory = new SqliteConnectionFactory(
            paths,
            new LocalDatabaseKeyProvider(paths, new FailingKeyStore()),
            new FixedTimeProvider(Now));

        Assert.Equal(LocalDataState.StorageUnavailable, await factory.EnsureReadyAsync());

        var exception = await Assert.ThrowsAsync<LocalDataUnavailableException>(() =>
            factory.OpenAsync(LocalDatabase.Cache));

        Assert.Equal(LocalDataState.StorageUnavailable, exception.State);
        Assert.Empty(Directory.GetFiles(_directory, "offline-*.db*"));
    }

    [Fact]
    public async Task OpenAsync_EncryptedFile_PlainConnectionCannotRead()
    {
        using var factory = CreateFactory();
        var cache = new SqliteLocalCache(factory, new FixedTimeProvider(Now));

        await cache.WriteAsync("public:sample", "value");

        var path = new LocalDataPaths(_directory).Cache;

        SqlCipherInitializer.EnsureInitialized();
        await using var plaintext = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
        }.ToString());
        await plaintext.OpenAsync();

        await Assert.ThrowsAsync<SqliteException>(() =>
            ScalarStringAsync(plaintext, "SELECT COUNT(*) FROM sqlite_master;"));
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

    private SqliteConnectionFactory CreateFactory() =>
        new(_directory, TestKey, new FixedTimeProvider(Now));

    private static async Task<string?> ScalarStringAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        var result = await command.ExecuteScalarAsync();

        return result is null or DBNull
            ? null
            : Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    private static bool LooksLikePlaintextSqlite(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        Span<byte> header = stackalloc byte[16];
        var read = stream.Read(header);

        return read == 16
            && Encoding.ASCII.GetString(header) == "SQLite format 3\0";
    }

    private static LocalDatabaseKey KeyFromBytes(byte start)
    {
        var bytes = Enumerable.Range(start, 32).Select(index => (byte)index).ToArray();

        return new LocalDatabaseKey(Convert.ToBase64String(bytes), bytes);
    }

    private sealed class FailingKeyStore : ILocalDataKeyStore
    {
        public Task<string?> TryReadAsync(CancellationToken ct = default) =>
            Task.FromException<string?>(new InvalidOperationException("read failed"));

        public Task SaveAsync(string keyBase64, CancellationToken ct = default) =>
            Task.FromException(new InvalidOperationException("save failed"));

        public Task RemoveAsync(CancellationToken ct = default) =>
            Task.FromException(new InvalidOperationException("remove failed"));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
