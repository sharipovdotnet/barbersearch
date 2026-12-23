using System.Globalization;
using BarberSearch.Mobile.Core.Offline;
using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Схема 3 хранилища outbox: миграции, квитанции, их атомарность и очистка.
/// </summary>
/// <remarks>
/// Файл настоящий, зашифрованный через фабрику; строки версий 1 и 2 создаются до первого
/// открытия стора, как это было бы после обновления приложения.
/// </remarks>
public sealed class SqliteOutboxStoreV3Tests : IDisposable
{
    private static readonly Guid OwnerId = Guid.Parse("9ee00000-0000-4000-8000-000000000001");
    private static readonly Guid OtherOwnerId = Guid.Parse("9ee00000-0000-4000-8000-000000000002");
    private static readonly Guid BarberId = Guid.Parse("9ee00000-0000-4000-8000-0000000000b1");
    private static readonly Guid ServiceId = Guid.Parse("9ee00000-0000-4000-8000-0000000000b2");
    private static readonly Guid SalonId = Guid.Parse("9ee00000-0000-4000-8000-0000000000c1");
    private static readonly Guid BookingId = Guid.Parse("9ee00000-0000-4000-8000-0000000000d1");
    private static readonly DateOnly SlotDate = new(2026, 12, 20);
    private static readonly DateTimeOffset SlotStart = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly LocalDatabaseKey TestKey = new(
        "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=",
        Convert.FromBase64String("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8="));

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "klipp-outbox-v3-" + Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public SqliteOutboxStoreV3Tests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "offline-outbox.db");
    }

    [Fact]
    public async Task SchemaVersionTwo_MigratesToThree_PreservesRowsSeqAndCreatesReceipts()
    {
        var id = Guid.Parse("9ee10000-0000-4000-8000-000000000001");
        await CreateV2DatabaseAsync();
        await InsertOperationAsync(
            seq: 3,
            id: id,
            kind: "RescheduleBooking",
            entityKey: OutboxEntityKeys.Booking(BookingId),
            idempotencyKey: "key-1",
            status: "Pending");

        var store = CreateStore();
        var operations = await store.GetOperationsAsync(OwnerId);

        var operation = Assert.Single(operations);

        Assert.Equal(id, operation.Id);
        Assert.Equal(OutboxOperationKind.RescheduleBooking, operation.Kind);
        Assert.Equal(3L, await ScalarLongAsync(
            $"SELECT seq FROM outbox_operation WHERE id = '{id.ToString("N", CultureInfo.InvariantCulture)}';"));
        Assert.Equal("3", await ScalarStringAsync(
            "SELECT value FROM outbox_meta WHERE key = 'schema_version';"));
        Assert.Equal(1L, await ScalarLongAsync(
            "SELECT COUNT(*) FROM sqlite_master "
            + "WHERE type = 'table' AND name = 'outbox_receipt';"));
        Assert.Equal(1L, await ScalarLongAsync(
            "SELECT COUNT(*) FROM sqlite_master "
            + "WHERE type = 'index' AND name = 'ix_outbox_receipt_owner_seen';"));
        Assert.Equal(0L, await ScalarLongAsync(
            "SELECT COUNT(*) FROM sqlite_master "
            + "WHERE type = 'table' AND name = 'outbox_operation_v2';"));

        var appended = await store.EnqueueAsync(
            OwnerId,
            BookingRequest("key-2"),
            Now.AddMinutes(1));

        Assert.Equal(4L, await ScalarLongAsync(
            $"SELECT seq FROM outbox_operation WHERE id = '{appended.Id.ToString("N", CultureInfo.InvariantCulture)}';"));
    }

    [Fact]
    public async Task SchemaVersionOne_MigratesThroughTwoToThree_PreservesRowAndSeq()
    {
        var id = Guid.Parse("9ee10000-0000-4000-8000-000000000002");
        await CreateV1DatabaseAsync();
        await InsertOperationAsync(
            seq: 5,
            id: id,
            kind: "CreateBooking",
            entityKey: OutboxEntityKeys.BookingDraft(Guid.Parse("9ee10000-0000-4000-8000-0000000000aa")),
            idempotencyKey: "key-1",
            status: "Pending",
            includeConflictColumn: false);

        var store = CreateStore();

        var operation = Assert.Single(await store.GetOperationsAsync(OwnerId));

        Assert.Equal(id, operation.Id);
        Assert.Equal(OutboxOperationKind.CreateBooking, operation.Kind);
        Assert.Equal(5L, await ScalarLongAsync(
            $"SELECT seq FROM outbox_operation WHERE id = '{id.ToString("N", CultureInfo.InvariantCulture)}';"));
        Assert.Equal("3", await ScalarStringAsync(
            "SELECT value FROM outbox_meta WHERE key = 'schema_version';"));
        Assert.Equal(1L, await ScalarLongAsync(
            "SELECT COUNT(*) FROM sqlite_master "
            + "WHERE type = 'table' AND name = 'outbox_receipt';"));

        var appended = await store.EnqueueAsync(OwnerId, BookingRequest("key-2"), Now.AddMinutes(1));

        Assert.Equal(6L, await ScalarLongAsync(
            $"SELECT seq FROM outbox_operation WHERE id = '{appended.Id.ToString("N", CultureInfo.InvariantCulture)}';"));
    }

    [Fact]
    public async Task ReceiptSchema_ColumnsAndIndex_MatchContract()
    {
        var store = CreateStore();
        await store.EnqueueAsync(OwnerId, BookingRequest("key-1"), Now);

        Assert.Equal(
            ["seq", "id", "owner_id", "kind", "entity_key", "booking_id", "completed_at", "seen_at"],
            await QueryStringsAsync("SELECT name FROM pragma_table_info('outbox_receipt');"));
        Assert.Equal(
            ["owner_id", "seen_at", "seq"],
            await QueryStringsAsync(
                "SELECT name FROM pragma_index_info('ix_outbox_receipt_owner_seen') "
                + "ORDER BY seqno;"));
    }

    [Fact]
    public async Task KnownKinds_NewBookingKinds_AreClaimable()
    {
        var store = CreateStore();
        var create = await store.EnqueueAsync(OwnerId, BookingRequest("key-1"), Now);
        var reschedule = await store.EnqueueAsync(
            OwnerId,
            OutboxOperations.RescheduleBooking(BookingId, SlotDate, SlotStart, null)
                with { IdempotencyKey = "key-2" },
            Now);

        var claimedCreate = await store.ClaimAsync(OwnerId, create.Id, Now);
        var claimedReschedule = await store.ClaimAsync(OwnerId, reschedule.Id, Now);

        Assert.NotNull(claimedCreate);
        Assert.Equal(OutboxOperationStatus.InFlight, claimedCreate!.Status);
        Assert.NotNull(claimedReschedule);
        Assert.Equal(OutboxOperationStatus.InFlight, claimedReschedule!.Status);
    }

    [Fact]
    public async Task CompleteWithReceipt_Success_DeletesRowAndWritesReceipt()
    {
        var store = CreateStore();
        var enqueued = await store.EnqueueAsync(OwnerId, BookingRequest("key-1"), Now);
        await store.ClaimAsync(OwnerId, enqueued.Id, Now);
        var completedAt = Now.AddMinutes(2);

        var snapshot = await store.CompleteWithReceiptAsync(
            OwnerId,
            enqueued.Id,
            OutboxOperationKind.CreateBooking,
            enqueued.EntityKey,
            BookingId,
            completedAt);

        Assert.NotNull(snapshot);
        Assert.Equal(enqueued.Id, snapshot!.Id);
        Assert.Empty(await store.GetOperationsAsync(OwnerId));

        var receipt = Assert.Single(await store.GetReceiptsAsync(OwnerId));

        Assert.Equal(enqueued.Id, receipt.OperationId);
        Assert.Equal(OutboxOperationKind.CreateBooking, receipt.Kind);
        Assert.Equal(enqueued.EntityKey, receipt.EntityKey);
        Assert.Equal(BookingId, receipt.BookingId);
        Assert.Equal(completedAt, receipt.CompletedAt);
        Assert.Null(receipt.SeenAt);
        Assert.Equal(1L, await ScalarLongAsync(
            "SELECT COUNT(*) FROM outbox_receipt WHERE id = $id;",
            command => command.Parameters.AddWithValue(
                "$id",
                enqueued.Id.ToString("N", CultureInfo.InvariantCulture))));
    }

    [Fact]
    public async Task CompleteWithReceipt_ConflictRow_ReturnsNullAndLeavesRow()
    {
        var store = CreateStore();
        var enqueued = await store.EnqueueAsync(OwnerId, BookingRequest("key-1"), Now);
        await store.ClaimAsync(OwnerId, enqueued.Id, Now);
        await store.MarkConflictAsync(
            OwnerId,
            enqueued.Id,
            new OutboxConflict(
                "booking.create.priceChanged",
                "bookings",
                Guid.Parse("9ee00000-0000-4000-8000-0000000000aa"),
                null,
                false,
                null),
            httpStatus: 409,
            errorCode: "booking.create.priceChanged",
            ["booking.create.priceChanged"],
            Now);

        var completed = await store.CompleteWithReceiptAsync(
            OwnerId,
            enqueued.Id,
            OutboxOperationKind.CreateBooking,
            enqueued.EntityKey,
            BookingId,
            Now);

        Assert.Null(completed);
        Assert.Equal(
            OutboxOperationStatus.Conflict,
            Assert.Single(await store.GetOperationsAsync(OwnerId)).Status);
        Assert.Empty(await store.GetReceiptsAsync(OwnerId));
    }

    [Fact]
    public async Task CompleteWithReceipt_ForeignOwnerOrWrongKind_ReturnsNullAndLeavesRow()
    {
        var store = CreateStore();
        var enqueued = await store.EnqueueAsync(OwnerId, BookingRequest("key-1"), Now);
        await store.ClaimAsync(OwnerId, enqueued.Id, Now);

        Assert.Null(await store.CompleteWithReceiptAsync(
            OtherOwnerId,
            enqueued.Id,
            OutboxOperationKind.CreateBooking,
            enqueued.EntityKey,
            BookingId,
            Now));
        Assert.Null(await store.CompleteWithReceiptAsync(
            OwnerId,
            enqueued.Id,
            OutboxOperationKind.RescheduleBooking,
            enqueued.EntityKey,
            BookingId,
            Now));
        Assert.Null(await store.CompleteWithReceiptAsync(
            OwnerId,
            enqueued.Id,
            OutboxOperationKind.CreateBooking,
            "booking-draft:other",
            BookingId,
            Now));

        Assert.Equal(1, await store.CountUnsentAsync(OwnerId));
        Assert.Empty(await store.GetReceiptsAsync(OwnerId));
    }

    [Fact]
    public async Task CompleteWithReceipt_DuplicateReceipt_RollsBackAndLeavesRow()
    {
        var store = CreateStore();
        var enqueued = await store.EnqueueAsync(OwnerId, BookingRequest("key-1"), Now);
        await store.ClaimAsync(OwnerId, enqueued.Id, Now);
        await ExecuteKeyedAsync(
            """
            INSERT INTO outbox_receipt (
                id, owner_id, kind, entity_key, booking_id, completed_at, seen_at)
            VALUES ($id, $owner, 'CreateBooking', $entity, NULL, $now, NULL);
            """,
            command =>
            {
                command.Parameters.AddWithValue(
                    "$id",
                    enqueued.Id.ToString("N", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue(
                    "$owner",
                    OwnerId.ToString("N", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue("$entity", enqueued.EntityKey);
                command.Parameters.AddWithValue("$now", Moment(Now));
            });

        await Assert.ThrowsAsync<OutboxStorageException>(() =>
            store.CompleteWithReceiptAsync(
                OwnerId,
                enqueued.Id,
                OutboxOperationKind.CreateBooking,
                enqueued.EntityKey,
                BookingId,
                Now));

        Assert.Equal(1, await store.CountUnsentAsync(OwnerId));
        Assert.Single(await store.GetReceiptsAsync(OwnerId));
    }

    [Fact]
    public async Task DeleteExpiredReceipts_RemovesSeenAndAnyOld_KeepsFresh()
    {
        var store = CreateStore();
        var seenOld = await CompleteAsync(store, "key-1", Now.AddHours(-1));
        var anyOld = await CompleteAsync(store, "key-2", Now.AddDays(-31));
        var fresh = await CompleteAsync(store, "key-3", Now.AddHours(-1));
        await store.MarkReceiptSeenAsync(OwnerId, seenOld, Now.AddDays(-8));

        var removed = await store.DeleteExpiredReceiptsAsync(
            OwnerId,
            Now.AddDays(-7),
            Now.AddDays(-30));

        Assert.Equal(2, removed);
        var remaining = Assert.Single(await store.GetReceiptsAsync(OwnerId));

        Assert.Equal(fresh, remaining.OperationId);
        Assert.NotEqual(anyOld, remaining.OperationId);
    }

    [Fact]
    public async Task DeleteExpiredReceipts_OtherOwner_LeavesReceipts()
    {
        var store = CreateStore();
        await CompleteAsync(store, "key-1", Now.AddDays(-31));
        var other = await CompleteAsync(store, "key-2", Now.AddDays(-31), OtherOwnerId);

        var removed = await store.DeleteExpiredReceiptsAsync(
            OwnerId,
            Now.AddDays(-7),
            Now.AddDays(-30));

        Assert.Equal(1, removed);
        Assert.Empty(await store.GetReceiptsAsync(OwnerId));
        var surviving = Assert.Single(await store.GetReceiptsAsync(OtherOwnerId));

        Assert.Equal(other, surviving.OperationId);
    }

    [Fact]
    public async Task ClearOwner_RemovesOperationsAndReceiptsOfOwnerOnly()
    {
        var store = CreateStore();
        await CompleteAsync(store, "key-1", Now);
        var ownerOperation = await store.EnqueueAsync(OwnerId, BookingRequest("key-2"), Now);
        var otherOperation = await store.EnqueueAsync(OtherOwnerId, BookingRequest("key-3"), Now);
        await store.ClaimAsync(OtherOwnerId, otherOperation.Id, Now);
        await store.CompleteWithReceiptAsync(
            OtherOwnerId,
            otherOperation.Id,
            OutboxOperationKind.CreateBooking,
            otherOperation.EntityKey,
            BookingId,
            Now);

        var removedOperations = await store.ClearOwnerAsync(OwnerId);

        Assert.Equal(ownerOperation.Id, Assert.Single(removedOperations).Id);
        Assert.Empty(await store.GetOperationsAsync(OwnerId));
        Assert.Empty(await store.GetReceiptsAsync(OwnerId));
        Assert.Empty(await store.GetOperationsAsync(OtherOwnerId));
        Assert.Single(await store.GetReceiptsAsync(OtherOwnerId));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Временный файл мог остаться занятым; уборка не должна ронять тест.
        }
        catch (UnauthorizedAccessException)
        {
            // То же для прав на удаление временного каталога.
        }
    }

    private static async Task<Guid> CompleteAsync(
        SqliteOutboxStore store,
        string key,
        DateTimeOffset completedAt,
        Guid? ownerId = null)
    {
        var owner = ownerId ?? OwnerId;
        var enqueued = await store.EnqueueAsync(owner, BookingRequest(key), Now);
        await store.ClaimAsync(owner, enqueued.Id, Now);
        await store.CompleteWithReceiptAsync(
            owner,
            enqueued.Id,
            OutboxOperationKind.CreateBooking,
            enqueued.EntityKey,
            BookingId,
            completedAt);

        return enqueued.Id;
    }

    private static OutboxEnqueueRequest BookingRequest(string key) =>
        OutboxOperations.CreateBooking(
            BarberId,
            ServiceId,
            null,
            SalonId,
            SlotDate,
            SlotStart,
            null,
            2400m) with { IdempotencyKey = key };

    private async Task CreateV1DatabaseAsync() =>
        await ExecutePlainAsync($"""
            CREATE TABLE outbox_operation (
                seq               INTEGER PRIMARY KEY AUTOINCREMENT,
                id                TEXT NOT NULL UNIQUE,
                owner_id          TEXT NOT NULL,
                kind              TEXT NOT NULL,
                entity_key        TEXT NOT NULL,
                payload           TEXT NOT NULL,
                payload_version   INTEGER NOT NULL DEFAULT 1,
                idempotency_key   TEXT NOT NULL,
                status            TEXT NOT NULL,
                attempts          INTEGER NOT NULL DEFAULT 0,
                created_at        TEXT NOT NULL,
                updated_at        TEXT NOT NULL,
                next_attempt_at   TEXT NULL,
                locked_at         TEXT NULL,
                last_http_status  INTEGER NULL,
                last_error_code   TEXT NULL,
                last_error_codes  TEXT NULL,
                CHECK (status IN ('Pending', 'InFlight', 'Failed')),
                CHECK (attempts >= 0),
                CHECK (payload_version >= 1)
            );
            CREATE UNIQUE INDEX ux_outbox_owner_idempotency
                ON outbox_operation(owner_id, idempotency_key);
            CREATE INDEX ix_outbox_owner_entity_seq
                ON outbox_operation(owner_id, entity_key, seq);
            CREATE INDEX ix_outbox_owner_status_seq
                ON outbox_operation(owner_id, status, seq);
            CREATE TABLE outbox_meta (
                key        TEXT NOT NULL PRIMARY KEY,
                value      TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            INSERT INTO outbox_meta (key, value, updated_at)
            VALUES ('schema_version', '1', $now);
            """,
            command => command.Parameters.AddWithValue("$now", Moment(Now)));

    private async Task CreateV2DatabaseAsync() =>
        await ExecutePlainAsync($"""
            CREATE TABLE outbox_operation (
                seq               INTEGER PRIMARY KEY AUTOINCREMENT,
                id                TEXT NOT NULL UNIQUE,
                owner_id          TEXT NOT NULL,
                kind              TEXT NOT NULL,
                entity_key        TEXT NOT NULL,
                payload           TEXT NOT NULL,
                payload_version   INTEGER NOT NULL DEFAULT 1,
                idempotency_key   TEXT NOT NULL,
                status            TEXT NOT NULL,
                attempts          INTEGER NOT NULL DEFAULT 0,
                created_at        TEXT NOT NULL,
                updated_at        TEXT NOT NULL,
                next_attempt_at   TEXT NULL,
                locked_at         TEXT NULL,
                last_http_status  INTEGER NULL,
                last_error_code   TEXT NULL,
                last_error_codes  TEXT NULL,
                conflict_json     TEXT NULL,
                CHECK (status IN ('Pending', 'InFlight', 'Failed', 'Conflict')),
                CHECK (attempts >= 0),
                CHECK (payload_version >= 1)
            );
            CREATE UNIQUE INDEX ux_outbox_owner_idempotency
                ON outbox_operation(owner_id, idempotency_key);
            CREATE INDEX ix_outbox_owner_entity_seq
                ON outbox_operation(owner_id, entity_key, seq);
            CREATE INDEX ix_outbox_owner_status_seq
                ON outbox_operation(owner_id, status, seq);
            CREATE TABLE outbox_meta (
                key        TEXT NOT NULL PRIMARY KEY,
                value      TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            INSERT INTO outbox_meta (key, value, updated_at)
            VALUES ('schema_version', '2', $now);
            """,
            command => command.Parameters.AddWithValue("$now", Moment(Now)));

    private async Task InsertOperationAsync(
        long seq,
        Guid id,
        string kind,
        string entityKey,
        string idempotencyKey,
        string status,
        bool includeConflictColumn = true)
    {
        var conflictColumn = includeConflictColumn ? ", conflict_json" : string.Empty;
        var conflictValue = includeConflictColumn ? ", NULL" : string.Empty;

        await ExecutePlainAsync(
            $"""
            INSERT INTO outbox_operation (
                seq, id, owner_id, kind, entity_key, payload, payload_version,
                idempotency_key, status, attempts, created_at, updated_at{conflictColumn})
            VALUES (
                $seq, $id, $owner, $kind, $entity, $payload, 1,
                $key, $status, 0, $now, $now{conflictValue});
            """,
            command =>
            {
                command.Parameters.AddWithValue("$seq", seq);
                command.Parameters.AddWithValue("$id", id.ToString("N", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue(
                    "$owner",
                    OwnerId.ToString("N", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue("$kind", kind);
                command.Parameters.AddWithValue("$entity", entityKey);
                command.Parameters.AddWithValue("$payload", "{}");
                command.Parameters.AddWithValue("$key", idempotencyKey);
                command.Parameters.AddWithValue("$status", status);
                command.Parameters.AddWithValue("$now", Moment(Now));
            });
    }

    private async Task ExecutePlainAsync(string sql, Action<SqliteCommand>? bind = null)
    {
        SqlCipherInitializer.EnsureInitialized();

        await using var connection = new SqliteConnection(DirectConnectionString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        bind?.Invoke(command);
        await command.ExecuteNonQueryAsync();
    }

    private async Task ExecuteKeyedAsync(string sql, Action<SqliteCommand>? bind = null)
    {
        await using var connection = await OpenKeyedDirectAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        bind?.Invoke(command);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<string?> ScalarStringAsync(
        string sql,
        Action<SqliteCommand>? bind = null)
    {
        await using var connection = await OpenKeyedDirectAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        bind?.Invoke(command);

        var result = await command.ExecuteScalarAsync();

        return result is null or DBNull
            ? null
            : Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    private async Task<long> ScalarLongAsync(string sql, Action<SqliteCommand>? bind = null)
    {
        await using var connection = await OpenKeyedDirectAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        bind?.Invoke(command);

        var result = await command.ExecuteScalarAsync();

        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private async Task<IReadOnlyList<string>> QueryStringsAsync(string sql)
    {
        await using var connection = await OpenKeyedDirectAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();

        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    private static string Moment(DateTimeOffset moment) =>
        moment.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private string DirectConnectionString() => new SqliteConnectionStringBuilder
    {
        DataSource = _databasePath,
        Pooling = false,
    }.ToString();

    private SqliteOutboxStore CreateStore(TimeProvider? timeProvider = null)
    {
        var clock = timeProvider ?? new FixedTimeProvider(Now);

        return new SqliteOutboxStore(
            new SqliteConnectionFactory(_directory, TestKey, clock),
            clock);
    }

    private async Task<SqliteConnection> OpenKeyedDirectAsync()
    {
        SqlCipherInitializer.EnsureInitialized();

        var connection = new SqliteConnection(DirectConnectionString());

        try
        {
            await connection.OpenAsync();

            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA key = \"x'{TestKey.RawKeyHex}'\";";
            await command.ExecuteNonQueryAsync();

            return connection;
        }
        catch
        {
            await connection.DisposeAsync();

            throw;
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
