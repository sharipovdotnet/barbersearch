using System.Globalization;
using System.Text;
using BarberSearch.Mobile.Core.Offline;
using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Миграция незашифрованных баз этапов 1–3 в SQLCipher и отказ от пересоздания повреждённых
/// или чужих баз.
/// </summary>
/// <remarks>
/// Тесты работают с настоящими файлами SQLite: создают открытые базы со схемами и данными,
/// затем фабрика должна перенести их через <c>sqlcipher_export</c>, сохранить строки, <c>seq</c>
/// и курсоры, убрать старые WAL/SHM и не оставить временных файлов. Отдельно проверяются
/// отсутствие ключа, неверный ключ, повреждённый файл и повтор после сбоя: исходный файл
/// остаётся на месте до успешной проверки.
/// </remarks>
public sealed class LocalDataMigrationTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly LocalDatabaseKey TestKey = KeyFromBytes(0);

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "klipp-local-migration-" + Guid.NewGuid().ToString("N"));

    public LocalDataMigrationTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public async Task PrepareAsync_PlaintextThreeDatabases_MigratesAndPreservesRowsSeqAndCursors()
    {
        await CreatePlaintextThreeDatabasesAsync();
        var paths = new LocalDataPaths(_directory);
        using var factory = new SqliteConnectionFactory(
            _directory,
            TestKey,
            new FixedTimeProvider(Now));

        var state = await factory.EnsureReadyAsync();

        Assert.Equal(LocalDataState.Ready, state);

        foreach (var database in LocalDataPaths.Databases)
        {
            var path = paths.For(database);
            Assert.False(LooksLikePlaintextSqlite(path), path);
        }

        Assert.Empty(Directory.GetFiles(_directory, "*.migrating"));

        await using (var cache = await factory.OpenAsync(LocalDatabase.Cache))
        {
            Assert.Equal(
                "cached-value",
                await ScalarStringAsync(cache, "SELECT payload FROM cache_entry WHERE key = 'public:sample';"));
            Assert.Equal(1L, await ScalarLongAsync(cache, "SELECT COUNT(*) FROM cache_entry;"));
        }

        await using (var outbox = await factory.OpenAsync(LocalDatabase.Outbox))
        {
            Assert.Equal(5L, await ScalarLongAsync(
                outbox,
                "SELECT seq FROM outbox_operation WHERE id = 'operation-1';"));
            Assert.Equal(
                "outbox-key",
                await ScalarStringAsync(
                    outbox,
                    "SELECT idempotency_key FROM outbox_operation WHERE seq = 5;"));
            Assert.Equal(5L, await ScalarLongAsync(
                outbox,
                "SELECT seq FROM sqlite_sequence WHERE name = 'outbox_operation';"));
        }

        await using (var sync = await factory.OpenAsync(LocalDatabase.Sync))
        {
            Assert.Equal(
                "cursor-1",
                await ScalarStringAsync(sync, "SELECT cursor FROM sync_state WHERE resource = 'bookings';"));
            Assert.Equal(
                "full-cursor",
                await ScalarStringAsync(
                    sync,
                    "SELECT full_cursor FROM sync_state WHERE resource = 'bookings';"));
            Assert.Equal(
                "1",
                await ScalarStringAsync(sync, "SELECT value FROM sync_meta WHERE key = 'schema_version';"));
        }
    }

    [Fact]
    public async Task PrepareAsync_PlaintextDatabaseWithWal_MigratesUncheckpointedRows()
    {
        var paths = new LocalDataPaths(_directory);
        var sourcePath = Path.Combine(_directory, "source.db");
        var sourceWal = sourcePath + "-wal";

        await using (var source = await OpenPlaintextAsync(sourcePath))
        {
            await ExecuteAsync(source, "PRAGMA journal_mode = WAL;");
            await ExecuteAsync(source, "PRAGMA wal_autocheckpoint = 0;");
            await ExecuteAsync(
                source,
                "CREATE TABLE cache_entry (key TEXT NOT NULL PRIMARY KEY, payload TEXT NOT NULL, saved_at TEXT NOT NULL);");
            await ExecuteAsync(
                source,
                "INSERT INTO cache_entry (key, payload, saved_at) VALUES ('public:wal', 'wal-value', '2026-12-01T10:00:00.0000000+00:00');");

            File.Copy(sourcePath, paths.Cache, overwrite: true);
            File.Copy(sourceWal, paths.Cache + "-wal", overwrite: true);
        }

        Assert.True(File.Exists(paths.Cache + "-wal"));
        Assert.True(new FileInfo(paths.Cache + "-wal").Length > 0);

        using var factory = new SqliteConnectionFactory(
            _directory,
            TestKey,
            new FixedTimeProvider(Now));

        Assert.Equal(LocalDataState.Ready, await factory.EnsureReadyAsync());
        Assert.False(LooksLikePlaintextSqlite(paths.Cache));
        Assert.False(File.Exists(paths.Cache + "-wal"));

        await using var cache = await factory.OpenAsync(LocalDatabase.Cache);

        Assert.Equal(
            "wal-value",
            await ScalarStringAsync(cache, "SELECT payload FROM cache_entry WHERE key = 'public:wal';"));
    }

    [Fact]
    public async Task PrepareAsync_MigrationFailure_KeepsOriginalAndRetries()
    {
        var paths = new LocalDataPaths(_directory);
        await CreatePlaintextThreeDatabasesAsync();
        Directory.CreateDirectory(paths.Cache + ".migrating");

        using var factory = new SqliteConnectionFactory(
            _directory,
            TestKey,
            new FixedTimeProvider(Now));

        var failed = await factory.EnsureReadyAsync();

        Assert.Equal(LocalDataState.StorageUnavailable, failed);
        Assert.True(LooksLikePlaintextSqlite(paths.Cache));

        await using (var plaintext = await OpenPlaintextAsync(paths.Cache))
        {
            Assert.Equal(1L, await ScalarLongAsync(plaintext, "SELECT COUNT(*) FROM cache_entry;"));
        }

        Directory.Delete(paths.Cache + ".migrating");
        Assert.Equal(LocalDataState.Ready, await factory.EnsureReadyAsync());
        Assert.False(LooksLikePlaintextSqlite(paths.Cache));

        await using var migrated = await factory.OpenAsync(LocalDatabase.Cache);

        Assert.Equal(1L, await ScalarLongAsync(migrated, "SELECT COUNT(*) FROM cache_entry;"));
    }

    [Fact]
    public async Task PrepareAsync_MissingKeyWithEncryptedDatabase_ReturnsKeyMissingAndDoesNotCreateKey()
    {
        await CreateEncryptedCacheAsync(TestKey);

        var paths = new LocalDataPaths(_directory);
        var keyStore = new InMemoryLocalDataKeyStore();
        var original = await File.ReadAllBytesAsync(paths.Cache);
        using var factory = new SqliteConnectionFactory(
            paths,
            new LocalDatabaseKeyProvider(paths, keyStore),
            new FixedTimeProvider(Now));

        var state = await factory.EnsureReadyAsync();

        Assert.Equal(LocalDataState.KeyMissing, state);
        Assert.Null(await keyStore.TryReadAsync());
        Assert.Equal(original, await File.ReadAllBytesAsync(paths.Cache));

        var exception = await Assert.ThrowsAsync<LocalDataUnavailableException>(() =>
            factory.OpenAsync(LocalDatabase.Cache));

        Assert.Equal(LocalDataState.KeyMissing, exception.State);
    }

    [Fact]
    public async Task PrepareAsync_WrongKeyWithEncryptedDatabase_ReturnsKeyInvalidAndKeepsFile()
    {
        await CreateEncryptedCacheAsync(TestKey);

        var paths = new LocalDataPaths(_directory);
        var otherKey = KeyFromBytes(32);
        var original = await File.ReadAllBytesAsync(paths.Cache);
        using var factory = new SqliteConnectionFactory(
            _directory,
            otherKey,
            new FixedTimeProvider(Now));

        var state = await factory.EnsureReadyAsync();

        Assert.Equal(LocalDataState.KeyInvalid, state);
        Assert.Equal(original, await File.ReadAllBytesAsync(paths.Cache));
        Assert.False(File.Exists(paths.Cache + ".migrating"));
    }

    [Fact]
    public async Task PrepareAsync_CorruptNonDatabaseFile_DoesNotRecreateFile()
    {
        var paths = new LocalDataPaths(_directory);
        var garbage = Encoding.ASCII.GetBytes("this-is-not-a-sqlite-database-and-not-a-key");
        await File.WriteAllBytesAsync(paths.Cache, garbage);
        using var factory = new SqliteConnectionFactory(
            _directory,
            TestKey,
            new FixedTimeProvider(Now));

        var state = await factory.EnsureReadyAsync();

        Assert.True(
            state is LocalDataState.KeyInvalid or LocalDataState.StorageUnavailable,
            state.ToString());
        Assert.Equal(garbage, await File.ReadAllBytesAsync(paths.Cache));
        Assert.False(File.Exists(paths.Cache + ".migrating"));
    }

    [Fact]
    public async Task PrepareAsync_AlreadyEncryptedDatabase_DoesNotRewriteFile()
    {
        await CreateEncryptedCacheAsync(TestKey);

        var paths = new LocalDataPaths(_directory);
        var original = await File.ReadAllBytesAsync(paths.Cache);
        using var factory = new SqliteConnectionFactory(
            _directory,
            TestKey,
            new FixedTimeProvider(Now));

        Assert.Equal(LocalDataState.Ready, await factory.EnsureReadyAsync());
        Assert.Equal(original, await File.ReadAllBytesAsync(paths.Cache));
        Assert.False(File.Exists(paths.Cache + ".migrating"));
        Assert.False(File.Exists(paths.Cache + "-wal"));
        Assert.False(File.Exists(paths.Cache + "-shm"));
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
            // Временный файл мог остаться занятым антивирусом; уборка не должна ронять тест.
        }
        catch (UnauthorizedAccessException)
        {
            // То же для прав на удаление временного файла.
        }
    }

    private async Task CreatePlaintextThreeDatabasesAsync()
    {
        var paths = new LocalDataPaths(_directory);

        await ExecutePlaintextScriptAsync(
            paths.Cache,
            """
            CREATE TABLE cache_entry (
                key TEXT NOT NULL PRIMARY KEY,
                payload TEXT NOT NULL,
                saved_at TEXT NOT NULL
            );
            INSERT INTO cache_entry (key, payload, saved_at)
            VALUES ('public:sample', 'cached-value', '2026-12-01T10:00:00.0000000+00:00');
            """);

        await ExecutePlaintextScriptAsync(
            paths.Outbox,
            """
            CREATE TABLE outbox_operation (
                seq INTEGER PRIMARY KEY AUTOINCREMENT,
                id TEXT NOT NULL UNIQUE,
                owner_id TEXT NOT NULL,
                kind TEXT NOT NULL,
                entity_key TEXT NOT NULL,
                payload TEXT NOT NULL,
                payload_version INTEGER NOT NULL DEFAULT 1,
                idempotency_key TEXT NOT NULL,
                status TEXT NOT NULL,
                attempts INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                next_attempt_at TEXT NULL,
                locked_at TEXT NULL,
                last_http_status INTEGER NULL,
                last_error_code TEXT NULL,
                last_error_codes TEXT NULL,
                conflict_json TEXT NULL
            );
            INSERT INTO outbox_operation (
                seq, id, owner_id, kind, entity_key, payload, idempotency_key,
                status, created_at, updated_at)
            VALUES (
                5, 'operation-1', 'owner-1', 'FavoriteSet', 'barber:1', '{}',
                'outbox-key', 'Pending', '2026-12-01T10:00:00.0000000+00:00',
                '2026-12-01T10:00:00.0000000+00:00');
            CREATE TABLE outbox_meta (
                key TEXT NOT NULL PRIMARY KEY,
                value TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            INSERT INTO outbox_meta (key, value, updated_at)
            VALUES ('schema_version', '2', '2026-12-01T10:00:00.0000000+00:00');
            """);

        await ExecutePlaintextScriptAsync(
            paths.Sync,
            """
            CREATE TABLE sync_state (
                owner_id TEXT NOT NULL,
                resource TEXT NOT NULL,
                cursor TEXT NULL,
                generation TEXT NULL,
                full_generation TEXT NULL,
                full_cursor TEXT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (owner_id, resource)
            );
            INSERT INTO sync_state (
                owner_id, resource, cursor, generation, full_generation, full_cursor, updated_at)
            VALUES (
                'owner-1', 'bookings', 'cursor-1', 'generation-1', 'full-generation-1',
                'full-cursor', '2026-12-01T10:00:00.0000000+00:00');
            CREATE TABLE sync_entity (
                owner_id TEXT NOT NULL,
                resource TEXT NOT NULL,
                entity_id TEXT NOT NULL,
                updated_at TEXT NULL,
                deleted_at TEXT NULL,
                is_deleted INTEGER NOT NULL,
                payload TEXT NULL,
                generation TEXT NOT NULL,
                stored_at TEXT NOT NULL,
                PRIMARY KEY (owner_id, resource, entity_id)
            );
            CREATE TABLE sync_meta (
                key TEXT NOT NULL PRIMARY KEY,
                value TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            INSERT INTO sync_meta (key, value, updated_at)
            VALUES ('schema_version', '1', '2026-12-01T10:00:00.0000000+00:00');
            """);
    }

    private async Task CreateEncryptedCacheAsync(LocalDatabaseKey key)
    {
        using var factory = new SqliteConnectionFactory(
            _directory,
            key,
            new FixedTimeProvider(Now));

        await using var connection = await factory.OpenAsync(LocalDatabase.Cache);
        await ExecuteAsync(
            connection,
            "CREATE TABLE cache_entry (key TEXT NOT NULL PRIMARY KEY, payload TEXT NOT NULL, saved_at TEXT NOT NULL);");
        await ExecuteAsync(
            connection,
            "INSERT INTO cache_entry (key, payload, saved_at) VALUES ('public:encrypted', 'value', '2026-12-01T10:00:00.0000000+00:00');");
    }

    private static async Task ExecutePlaintextScriptAsync(string path, string sql)
    {
        await using var connection = await OpenPlaintextAsync(path);

        await ExecuteAsync(connection, sql);
    }

    private static async Task<SqliteConnection> OpenPlaintextAsync(string path)
    {
        SqlCipherInitializer.EnsureInitialized();

        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());

        await connection.OpenAsync();

        return connection;
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarLongAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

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

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
