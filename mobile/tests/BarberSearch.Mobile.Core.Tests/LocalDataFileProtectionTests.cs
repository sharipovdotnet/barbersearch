using BarberSearch.Mobile.Core.Offline;
using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Платформенный хук защиты файлов получает базу уже в режиме WAL: sidecar-файлы существуют и
/// защищаются вместе с основной базой до того, как хранилище выполнит свой SQL.
/// </summary>
public sealed class LocalDataFileProtectionTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly LocalDatabaseKey TestKey = KeyFromBytes(0);

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "klipp-file-protection-" + Guid.NewGuid().ToString("N"));

    public LocalDataFileProtectionTests() => Directory.CreateDirectory(_directory);

    [Theory]
    [InlineData(LocalDatabase.Cache, "offline-cache.db")]
    [InlineData(LocalDatabase.Outbox, "offline-outbox.db")]
    [InlineData(LocalDatabase.Sync, "offline-sync.db")]
    public async Task OpenAsync_DatabaseWithProtectionHook_ProtectsExistingWalSidecars(
        LocalDatabase database,
        string fileName)
    {
        var protection = new RecordingFileProtection();
        using var factory = new SqliteConnectionFactory(
            _directory,
            TestKey,
            new FixedTimeProvider(Now),
            fileProtection: protection);

        await using var connection = await factory.OpenAsync(database);

        var call = Assert.Single(protection.Calls);
        var path = Path.Combine(_directory, fileName);

        Assert.Equal(path, call.Path);
        Assert.True(call.WalExists);
        Assert.True(call.ShmExists);
        Assert.True(File.Exists(path + "-wal"));
        Assert.True(File.Exists(path + "-shm"));
    }

    [Fact]
    public async Task OpenAsync_RepeatedOpen_ReappliesProtectionWithSidecars()
    {
        var protection = new RecordingFileProtection();
        using var factory = new SqliteConnectionFactory(
            _directory,
            TestKey,
            new FixedTimeProvider(Now),
            fileProtection: protection);

        await using (var first = await factory.OpenAsync(LocalDatabase.Outbox))
        {
            Assert.NotNull(first);
        }

        await using (var second = await factory.OpenAsync(LocalDatabase.Outbox))
        {
            Assert.NotNull(second);
        }

        Assert.Equal(2, protection.Calls.Count);
        Assert.All(protection.Calls, call =>
        {
            Assert.True(call.WalExists);
            Assert.True(call.ShmExists);
        });
    }

    [Fact]
    public async Task OutboxStore_EnqueueAfterFactoryWal_ProtectsSidecarsAndStillWorks()
    {
        var ownerId = Guid.Parse("f2000000-0000-4000-8000-000000000001");
        var protection = new RecordingFileProtection();
        using var factory = new SqliteConnectionFactory(
            _directory,
            TestKey,
            new FixedTimeProvider(Now),
            fileProtection: protection);
        var store = new SqliteOutboxStore(factory, new FixedTimeProvider(Now));

        await store.EnqueueAsync(
            ownerId,
            new OutboxEnqueueRequest(
                OutboxOperationKind.FavoriteSet,
                "barber:1",
                "{}",
                "key-1"),
            Now);

        Assert.NotEmpty(protection.Calls);
        Assert.All(protection.Calls, call =>
        {
            Assert.True(call.WalExists);
            Assert.True(call.ShmExists);
        });
        Assert.Equal(1, await store.CountUnsentAsync(ownerId));
    }

    [Fact]
    public async Task OpenAsync_ProtectionThrows_StillReturnsUsableConnection()
    {
        using var factory = new SqliteConnectionFactory(
            _directory,
            TestKey,
            new FixedTimeProvider(Now),
            fileProtection: new ThrowingFileProtection());

        await using var connection = await factory.OpenAsync(LocalDatabase.Outbox);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master;";
        await command.ExecuteScalarAsync();

        Assert.Equal(LocalDataState.Ready, factory.State);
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

    private static LocalDatabaseKey KeyFromBytes(byte start)
    {
        var bytes = Enumerable.Range(start, 32).Select(index => (byte)index).ToArray();

        return new LocalDatabaseKey(Convert.ToBase64String(bytes), bytes);
    }

    /// <summary>
    /// Запоминает вызовы хука и наличие sidecar-файлов в момент вызова.
    /// </summary>
    private sealed class RecordingFileProtection : ILocalDataFileProtection
    {
        private readonly object _gate = new();
        private readonly List<ProtectionCall> _calls = [];

        public IReadOnlyList<ProtectionCall> Calls
        {
            get
            {
                lock (_gate)
                {
                    return [.. _calls];
                }
            }
        }

        public Task ProtectAsync(string databasePath, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            var call = new ProtectionCall(
                databasePath,
                File.Exists(databasePath + "-wal"),
                File.Exists(databasePath + "-shm"));

            lock (_gate)
            {
                _calls.Add(call);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Файлы, которые хук видел в момент вызова.
    /// </summary>
    /// <param name="Path">Путь основной базы.</param>
    /// <param name="WalExists">Существовал ли <c>-wal</c>.</param>
    /// <param name="ShmExists">Существовал ли <c>-shm</c>.</param>
    private sealed record ProtectionCall(string Path, bool WalExists, bool ShmExists);

    /// <summary>
    /// Хук, который всегда падает: открытие не должно из-за этого ломаться.
    /// </summary>
    private sealed class ThrowingFileProtection : ILocalDataFileProtection
    {
        public Task ProtectAsync(string databasePath, CancellationToken ct = default) =>
            Task.FromException(new InvalidOperationException("protection failed"));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
