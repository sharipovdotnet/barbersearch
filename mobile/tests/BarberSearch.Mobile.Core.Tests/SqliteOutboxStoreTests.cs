using System.Globalization;
using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Offline;
using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// SQLite-хранилище outbox: схема, слияние, переходы, восстановление, очистка и fail-closed.
/// </summary>
/// <remarks>
/// Каждый тест получает свой временный каталог: файл и пул соединений не должны смешиваться
/// между тестами. Правила слияния проверяются на настоящих SQL-запросах, а не на копии логики.
/// </remarks>
public sealed class SqliteOutboxStoreTests : IDisposable
{
    private static readonly Guid OwnerId = Guid.Parse("9e800000-0000-4000-8000-000000000001");
    private static readonly Guid OtherOwnerId = Guid.Parse("9e800000-0000-4000-8000-000000000002");
    private static readonly Guid BarberId = Guid.Parse("9e800000-0000-4000-8000-0000000000b1");
    private static readonly Guid OtherBarberId = Guid.Parse("9e800000-0000-4000-8000-0000000000b2");
    private static readonly Guid BookingId = Guid.Parse("9e800000-0000-4000-8000-0000000000d1");
    private static readonly Guid ReviewId = Guid.Parse("9e800000-0000-4000-8000-0000000000c1");
    private static readonly Guid RequestId = Guid.Parse("9e800000-0000-4000-8000-0000000000e1");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly string[] ExpectedIndexNames =
    [
        "ix_outbox_owner_entity_seq",
        "ix_outbox_owner_status_seq",
        "ux_outbox_owner_idempotency",
    ];

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "klipp-outbox-store-" + Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public SqliteOutboxStoreTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "offline-outbox.db");
    }

    [Fact]
    public async Task Database_CreatedLazilyOnFirstOperation()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));

        Assert.False(File.Exists(_databasePath));

        await store.EnqueueAsync(OwnerId, FavoriteRequest(BarberId, true, "key-1"), Now);

        Assert.True(File.Exists(_databasePath));
    }

    [Fact]
    public async Task Enqueue_ReadRoundTrip_PreservesPayloadVersionAndOrder()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var first = await store.EnqueueAsync(
            OwnerId,
            MessageRequest(RequestId, "первое", "key-1"),
            Now);
        var second = await store.EnqueueAsync(
            OwnerId,
            MessageRequest(RequestId, "второе", "key-2"),
            Now.AddSeconds(1));

        var operations = await store.GetOperationsAsync(OwnerId);

        Assert.Equal(2, operations.Count);
        Assert.Equal(first.Id, operations[0].Id);
        Assert.Equal(second.Id, operations[1].Id);
        Assert.Equal("key-1", operations[0].IdempotencyKey);
        Assert.Equal("key-2", operations[1].IdempotencyKey);

        var payload = JsonSerializer.Deserialize<SupportMessageSendPayload>(
            operations[0].PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal(RequestId, payload.RequestId);
        Assert.Equal("первое", payload.Body);
        Assert.Equal(2, await store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task Enqueue_SameOwnerAndKey_ReturnsExistingRow()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var request = FavoriteRequest(BarberId, true, "same-key");

        var first = await store.EnqueueAsync(OwnerId, request, Now);
        var second = await store.EnqueueAsync(OwnerId, request, Now.AddMinutes(1));

        Assert.Equal(first.Id, second.Id);
        Assert.Equal("same-key", second.IdempotencyKey);
        Assert.Equal(1, await store.CountUnsentAsync(OwnerId));

        // Тот же ключ у другого владельца — отдельная строка.
        await store.EnqueueAsync(OtherOwnerId, request, Now);

        Assert.Equal(1, await store.CountUnsentAsync(OtherOwnerId));
    }

    [Fact]
    public async Task Enqueue_PendingWithoutAttempts_ReplacesPayloadAndKeepsKey()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var first = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-1"),
            Now);
        var second = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, false, "key-2"),
            Now.AddSeconds(5));

        Assert.Equal(first.Id, second.Id);
        Assert.Equal("key-1", second.IdempotencyKey);

        var operation = Assert.Single(await store.GetOperationsAsync(OwnerId));
        var payload = JsonSerializer.Deserialize<FavoriteSetPayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.False(payload.IsFavorite);
        Assert.Equal(Now.AddSeconds(5), operation.UpdatedAt);
    }

    [Fact]
    public async Task Enqueue_OperationInFlight_AppendsNewRow()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var first = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-1"),
            Now);

        await store.ClaimAsync(OwnerId, first.Id, Now);

        var second = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, false, "key-2"),
            Now.AddSeconds(1));

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal("key-2", second.IdempotencyKey);

        var operations = await store.GetOperationsAsync(OwnerId);

        Assert.Equal(2, operations.Count);
        Assert.Equal(OutboxOperationStatus.InFlight, operations[0].Status);
        Assert.Equal(OutboxOperationStatus.Pending, operations[1].Status);
    }

    [Fact]
    public async Task Enqueue_OnlyFailedRows_ReplacedByNewPendingWithNewKey()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var first = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-1"),
            Now);

        await store.ClaimAsync(OwnerId, first.Id, Now);
        await store.MarkAsync(
            OwnerId,
            first.Id,
            OutboxOperationStatus.Failed,
            httpStatus: 400,
            errorCode: "user.addFavorite.self",
            ["user.addFavorite.self"],
            nextAttemptAt: null,
            Now);

        var second = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-2"),
            Now.AddMinutes(1));

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal("key-2", second.IdempotencyKey);

        var operation = Assert.Single(await store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Equal(0, operation.Attempts);
    }

    [Fact]
    public async Task Enqueue_SingleActiveBookingCancel_ReturnsExistingRow()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var first = await store.EnqueueAsync(
            OwnerId,
            BookingCancelRequest("key-1"),
            Now);
        var second = await store.EnqueueAsync(
            OwnerId,
            BookingCancelRequest("key-2"),
            Now);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, await store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task Enqueue_ReviewDelete_ReplacesPendingReviewUpdate()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var update = Request(
            OutboxOperationKind.ReviewUpdate,
            OutboxEntityKeys.Review(ReviewId),
            new ReviewUpdatePayload(ReviewId, 4, "правка"),
            "key-1");
        var delete = Request(
            OutboxOperationKind.ReviewDelete,
            OutboxEntityKeys.Review(ReviewId),
            new ReviewDeletePayload(ReviewId),
            "key-2");

        await store.EnqueueAsync(OwnerId, update, Now);
        await store.EnqueueAsync(OwnerId, delete, Now);

        var operation = Assert.Single(await store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationKind.ReviewDelete, operation.Kind);
        Assert.Equal("key-2", operation.IdempotencyKey);
    }

    [Fact]
    public async Task Claim_Mark_Complete_TransitionsStatusesAndDeletes()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var enqueued = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-1"),
            Now);

        var claimed = await store.ClaimAsync(OwnerId, enqueued.Id, Now.AddSeconds(1));

        Assert.NotNull(claimed);
        Assert.Equal(OutboxOperationStatus.InFlight, claimed!.Status);
        Assert.Equal(1, claimed.Attempts);

        var failed = await store.MarkAsync(
            OwnerId,
            enqueued.Id,
            OutboxOperationStatus.Failed,
            httpStatus: 409,
            errorCode: "user.addFavorite.duplicate",
            ["user.addFavorite.duplicate"],
            nextAttemptAt: null,
            Now.AddSeconds(2));

        Assert.NotNull(failed);
        Assert.Equal(OutboxOperationStatus.Failed, failed!.Status);
        Assert.Equal(409, failed.LastHttpStatus);
        Assert.Equal("user.addFavorite.duplicate", failed.LastErrorCode);
        Assert.Collection(
            failed.LastErrorCodes,
            code => Assert.Equal("user.addFavorite.duplicate", code));

        var retried = await store.RetryAsync(OwnerId, enqueued.Id, Now.AddSeconds(3));

        Assert.NotNull(retried);
        Assert.Equal(OutboxOperationStatus.Pending, retried!.Status);
        Assert.Null(retried.LastHttpStatus);
        Assert.Null(retried.LastErrorCode);
        Assert.Empty(retried.LastErrorCodes);
        Assert.Equal(1, retried.Attempts);
        Assert.Equal("key-1", retried.IdempotencyKey);

        var completed = await store.CompleteAsync(OwnerId, enqueued.Id);

        Assert.NotNull(completed);
        Assert.Equal(OutboxOperationStatus.Pending, completed!.Status);
        Assert.Empty(await store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task Claim_SecondCallAndClaimAfterFailed_ReturnsNull()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var enqueued = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-1"),
            Now);

        Assert.NotNull(await store.ClaimAsync(OwnerId, enqueued.Id, Now));
        Assert.Null(await store.ClaimAsync(OwnerId, enqueued.Id, Now));

        await store.MarkAsync(
            OwnerId,
            enqueued.Id,
            OutboxOperationStatus.Failed,
            httpStatus: 400,
            errorCode: null,
            [],
            nextAttemptAt: null,
            Now);

        Assert.Null(await store.ClaimAsync(OwnerId, enqueued.Id, Now));
    }

    [Fact]
    public async Task Retry_AndDelete_InFlightOperation_AreRejected()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var enqueued = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-1"),
            Now);

        await store.ClaimAsync(OwnerId, enqueued.Id, Now);

        Assert.Null(await store.RetryAsync(OwnerId, enqueued.Id, Now));
        Assert.Null(await store.DeleteAsync(OwnerId, enqueued.Id));
        Assert.Equal(1, await store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task RecoverInFlight_AllOwners_ResetsStatusWithoutChangingKeyOrAttempts()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var mine = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-1"),
            Now);
        var other = await store.EnqueueAsync(
            OtherOwnerId,
            FavoriteRequest(OtherBarberId, true, "key-2"),
            Now);

        await store.ClaimAsync(OwnerId, mine.Id, Now);
        await store.ClaimAsync(OtherOwnerId, other.Id, Now);

        var recovered = await store.RecoverInFlightAsync(Now.AddMinutes(1));

        Assert.Equal(2, recovered);

        foreach (var operation in await store.GetOperationsAsync(OwnerId))
        {
            Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
            Assert.Equal(1, operation.Attempts);
            Assert.Equal("key-1", operation.IdempotencyKey);
        }

        foreach (var operation in await store.GetOperationsAsync(OtherOwnerId))
        {
            Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
            Assert.Equal(1, operation.Attempts);
            Assert.Equal("key-2", operation.IdempotencyKey);
        }
    }

    [Fact]
    public async Task ClearOwner_AllStatuses_DeletesOnlyThatOwner()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var pending = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-1"),
            Now);
        var inFlight = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(OtherBarberId, true, "key-2"),
            Now);
        await store.EnqueueAsync(
            OtherOwnerId,
            FavoriteRequest(OtherBarberId, true, "key-3"),
            Now);
        await store.ClaimAsync(OwnerId, inFlight.Id, Now);

        var removed = await store.ClearOwnerAsync(OwnerId);

        Assert.Equal(2, removed.Count);
        Assert.Contains(removed, operation => operation.Id == pending.Id);
        Assert.Contains(removed, operation => operation.Id == inFlight.Id);
        Assert.Empty(await store.GetOperationsAsync(OwnerId));
        Assert.Equal(1, await store.CountUnsentAsync(OtherOwnerId));
    }

    [Fact]
    public async Task DeleteExpiredFailed_OldFailedOnly_RemovesFailedAndKeepsPending()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var oldFailed = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-1"),
            Now.AddDays(-40));
        await store.ClaimAsync(OwnerId, oldFailed.Id, Now.AddDays(-40));
        await store.MarkAsync(
            OwnerId,
            oldFailed.Id,
            OutboxOperationStatus.Failed,
            httpStatus: 400,
            errorCode: null,
            [],
            nextAttemptAt: null,
            Now.AddDays(-40));

        var freshFailed = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(OtherBarberId, true, "key-2"),
            Now);
        await store.ClaimAsync(OwnerId, freshFailed.Id, Now);
        await store.MarkAsync(
            OwnerId,
            freshFailed.Id,
            OutboxOperationStatus.Failed,
            httpStatus: 400,
            errorCode: null,
            [],
            nextAttemptAt: null,
            Now);

        var oldPending = await store.EnqueueAsync(
            OwnerId,
            BookingCancelRequest("key-3"),
            Now.AddDays(-60));

        var deleted = await store.DeleteExpiredFailedAsync(Now.AddDays(-30));

        Assert.Equal(1, deleted);

        var remaining = await store.GetOperationsAsync(OwnerId);

        Assert.Equal(2, remaining.Count);
        Assert.Contains(remaining, operation => operation.Id == freshFailed.Id);
        Assert.Contains(remaining, operation => operation.Id == oldPending.Id);
    }

    [Fact]
    public async Task NewInstanceOnSameFile_ReadsSavedRowsWithSameKey()
    {
        var first = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var enqueued = await first.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-1"),
            Now);

        var second = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var operation = Assert.Single(await second.GetOperationsAsync(OwnerId));

        Assert.Equal(enqueued.Id, operation.Id);
        Assert.Equal("key-1", operation.IdempotencyKey);
        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
    }

    [Fact]
    public async Task ConcurrentOperations_ManyTasks_DoNotThrow()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var barbers = Enumerable.Range(0, 16).Select(_ => Guid.NewGuid()).ToArray();

        var tasks = barbers.Select((barber, index) => Task.Run(async () =>
        {
            var request = Request(
                OutboxOperationKind.FavoriteSet,
                OutboxEntityKeys.Barber(barber),
                new FavoriteSetPayload(barber, true),
                "key-" + index.ToString(CultureInfo.InvariantCulture));

            await store.EnqueueAsync(OwnerId, request, Now);

            _ = await store.GetOperationsAsync(OwnerId);
        }));

        await Task.WhenAll(tasks);

        Assert.Equal(16, await store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task UnavailablePath_ReadsEmptyAndEnqueueThrows()
    {
        var blocker = Path.Combine(_directory, "blocker");
        await File.WriteAllTextAsync(blocker, "not a directory");

        var store = new SqliteOutboxStore(
            Path.Combine(blocker, "offline-outbox.db"),
            new FixedTimeProvider(Now));

        Assert.Empty(await store.GetOperationsAsync(OwnerId));
        Assert.Equal(0, await store.CountUnsentAsync(OwnerId));
        Assert.Null(await store.GetMetaAsync("owner_id"));
        Assert.Throws<OutboxStorageException>(() =>
            store.EnqueueAsync(OwnerId, FavoriteRequest(BarberId, true, "key-1"), Now)
                .GetAwaiter()
                .GetResult());
    }

    [Fact]
    public async Task UnsupportedPayloadVersion_MarkedFailedAndNotClaimable()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var enqueued = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-1"),
            Now);

        await ExecuteAsync(
            $"UPDATE outbox_operation SET payload_version = 2 WHERE id = '{enqueued.Id:N}';");

        var operation = Assert.Single(await store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Failed, operation.Status);
        Assert.Equal("outbox.unsupportedPayloadVersion", operation.LastErrorCode);
        Assert.Null(await store.ClaimAsync(OwnerId, operation.Id, Now));
    }

    [Fact]
    public async Task UnsupportedSchemaVersion_FailsClosedAndKeepsRows()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        await store.EnqueueAsync(OwnerId, FavoriteRequest(BarberId, true, "key-1"), Now);
        await ExecuteAsync("UPDATE outbox_meta SET value = '3' WHERE key = 'schema_version';");

        var newer = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));

        Assert.Empty(await newer.GetOperationsAsync(OwnerId));
        Assert.Equal(0, await newer.CountUnsentAsync(OwnerId));
        Assert.Throws<OutboxStorageException>(() =>
            newer.ClaimAsync(OwnerId, Guid.Empty, Now).GetAwaiter().GetResult());
        Assert.Throws<OutboxStorageException>(() =>
            newer.EnqueueAsync(OwnerId, FavoriteRequest(BarberId, false, "key-2"), Now)
                .GetAwaiter()
                .GetResult());

        // Строки не удаляются: новая версия приложения должна увидеть их на месте.
        Assert.Equal(1L, await CountRowsAsync());
    }

    [Fact]
    public async Task FreshDatabase_CreatesSchemaVersionTwoWithConflictColumnAndCheck()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        await store.EnqueueAsync(OwnerId, FavoriteRequest(BarberId, true, "key-1"), Now);

        Assert.Equal(
            "2",
            await ScalarStringAsync("SELECT value FROM outbox_meta WHERE key = 'schema_version';"));
        Assert.True(await ColumnExistsAsync("conflict_json"));
        Assert.Contains(
            "'Conflict'",
            await ScalarStringAsync(
                "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'outbox_operation';"));
        Assert.Equal(
            ExpectedIndexNames,
            await QueryStringsAsync(
                "SELECT name FROM sqlite_master WHERE type = 'index' "
                + "AND tbl_name = 'outbox_operation' AND name NOT LIKE 'sqlite_%' ORDER BY name;"));
    }

    [Fact]
    public async Task SchemaVersionOne_MigratesToTwo_PreservesRowsSeqKeysAndIndexes()
    {
        var firstId = Guid.Parse("9e820000-0000-4000-8000-000000000001");
        var secondId = Guid.Parse("9e820000-0000-4000-8000-000000000002");

        await CreateV1DatabaseAsync();
        await InsertV1RowAsync(
            seq: 3,
            id: firstId,
            ownerId: OwnerId,
            kind: "ReviewUpdate",
            entityKey: OutboxEntityKeys.Review(ReviewId),
            payload: JsonSerializer.Serialize(
                new ReviewUpdatePayload(ReviewId, 4, "старое"),
                ApiJson.Options),
            idempotencyKey: "key-1",
            status: "Pending",
            attempts: 1,
            now: Now);
        await InsertV1RowAsync(
            seq: 9,
            id: secondId,
            ownerId: OwnerId,
            kind: "FavoriteSet",
            entityKey: OutboxEntityKeys.Barber(OtherBarberId),
            payload: JsonSerializer.Serialize(
                new FavoriteSetPayload(OtherBarberId, true),
                ApiJson.Options),
            idempotencyKey: "key-2",
            status: "InFlight",
            attempts: 0,
            now: Now);

        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var operations = await store.GetOperationsAsync(OwnerId);

        Assert.Equal(2, operations.Count);
        Assert.Equal(firstId, operations[0].Id);
        Assert.Equal(secondId, operations[1].Id);
        Assert.Equal("key-1", operations[0].IdempotencyKey);
        Assert.Equal("key-2", operations[1].IdempotencyKey);
        Assert.Equal(OutboxOperationStatus.Pending, operations[0].Status);
        Assert.Equal(OutboxOperationStatus.InFlight, operations[1].Status);
        Assert.Equal(
            "2",
            await ScalarStringAsync("SELECT value FROM outbox_meta WHERE key = 'schema_version';"));
        Assert.True(await ColumnExistsAsync("conflict_json"));
        Assert.Contains(
            "'Conflict'",
            await ScalarStringAsync(
                "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'outbox_operation';"));
        Assert.Equal(0L, await ScalarLongAsync(
            "SELECT COUNT(*) FROM sqlite_master "
            + "WHERE type = 'table' AND name = 'outbox_operation_v2';"));
        Assert.Equal(
            ExpectedIndexNames,
            await QueryStringsAsync(
                "SELECT name FROM sqlite_master WHERE type = 'index' "
                + "AND tbl_name = 'outbox_operation' AND name NOT LIKE 'sqlite_%' ORDER BY name;"));
        Assert.Equal(
            3L,
            await ScalarLongAsync(
                $"SELECT seq FROM outbox_operation WHERE id = '{firstId:N}';"));
        Assert.Equal(
            9L,
            await ScalarLongAsync(
                $"SELECT seq FROM outbox_operation WHERE id = '{secondId:N}';"));

        var appended = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-3"),
            Now.AddMinutes(1));

        Assert.Equal(
            10L,
            await ScalarLongAsync(
                $"SELECT seq FROM outbox_operation WHERE id = '{appended.Id:N}';"));
        Assert.Equal(
            10L,
            await ScalarLongAsync(
                "SELECT seq FROM sqlite_sequence WHERE name = 'outbox_operation';"));
    }

    [Fact]
    public async Task SchemaVersionOne_MigrationFailure_RollsBackAndKeepsVersionOne()
    {
        await CreateV1DatabaseAsync(withLastErrorCodes: false);
        await InsertV1RowAsync(
            seq: 1,
            id: Guid.Parse("9e820000-0000-4000-8000-000000000003"),
            ownerId: OwnerId,
            kind: "FavoriteSet",
            entityKey: OutboxEntityKeys.Barber(BarberId),
            payload: JsonSerializer.Serialize(
                new FavoriteSetPayload(BarberId, true),
                ApiJson.Options),
            idempotencyKey: "key-1",
            status: "Pending",
            attempts: 0,
            now: Now,
            withLastErrorCodes: false);

        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));

        Assert.Empty(await store.GetOperationsAsync(OwnerId));
        await Assert.ThrowsAsync<OutboxStorageException>(() =>
            store.EnqueueAsync(OwnerId, FavoriteRequest(BarberId, false, "key-2"), Now));

        Assert.Equal(
            "1",
            await ScalarStringAsync("SELECT value FROM outbox_meta WHERE key = 'schema_version';"));
        Assert.False(await ColumnExistsAsync("conflict_json"));
        Assert.Equal(1L, await CountRowsAsync());
        Assert.Equal(0L, await ScalarLongAsync(
            "SELECT COUNT(*) FROM sqlite_master "
            + "WHERE type = 'table' AND name = 'outbox_operation_v2';"));
    }

    [Fact]
    public async Task MarkConflict_ResolveConflict_RoundTripsSnapshotAndKeepsIdentity()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var enqueued = await store.EnqueueAsync(
            OwnerId,
            Request(
                OutboxOperationKind.ReviewUpdate,
                OutboxEntityKeys.Review(ReviewId),
                new ReviewUpdatePayload(ReviewId, 4, "старое", Now.AddHours(-1)),
                "key-1"),
            Now);

        await store.ClaimAsync(OwnerId, enqueued.Id, Now);

        var conflict = new OutboxConflict(
            "review.update.concurrencyConflict",
            "reviews",
            ReviewId,
            Now.AddHours(1),
            false,
            "{}");
        var marked = await store.MarkConflictAsync(
            OwnerId,
            enqueued.Id,
            conflict,
            httpStatus: 409,
            errorCode: "review.update.concurrencyConflict",
            ["review.update.concurrencyConflict"],
            Now.AddMinutes(1));

        Assert.NotNull(marked);
        Assert.Equal(OutboxOperationStatus.Conflict, marked!.Status);
        Assert.Equal(conflict, marked.Conflict);
        Assert.Null(marked.NextAttemptAt);
        Assert.Equal(409, marked.LastHttpStatus);
        Assert.Equal(conflict, (await store.GetOperationAsync(OwnerId, enqueued.Id))!.Conflict);

        var payload = OutboxOperations.UpdateReview(ReviewId, 5, "новое", Now.AddHours(1))
            .PayloadJson;
        var resolved = await store.ResolveConflictAsync(
            OwnerId,
            enqueued.Id,
            payload,
            Now.AddMinutes(2));

        Assert.NotNull(resolved);
        Assert.Equal(OutboxOperationStatus.Pending, resolved!.Status);
        Assert.Null(resolved.Conflict);
        Assert.Null(resolved.LastHttpStatus);
        Assert.Null(resolved.LastErrorCode);
        Assert.Empty(resolved.LastErrorCodes);
        Assert.Equal(payload, resolved.PayloadJson);
        Assert.Equal(enqueued.Id, resolved.Id);
        Assert.Equal(enqueued.IdempotencyKey, resolved.IdempotencyKey);
        Assert.Equal(enqueued.Kind, resolved.Kind);
        Assert.Equal(enqueued.EntityKey, resolved.EntityKey);
        Assert.Equal(1, resolved.Attempts);
        Assert.Null(await store.ResolveConflictAsync(
            OwnerId,
            enqueued.Id,
            payload,
            Now.AddMinutes(3)));
    }

    [Fact]
    public async Task MarkConflict_NotInFlight_ReturnsNull()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var enqueued = await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-1"),
            Now);

        Assert.Null(await store.MarkConflictAsync(
            OwnerId,
            enqueued.Id,
            new OutboxConflict("conflict", "favorites", BarberId, Now, false, "{}"),
            httpStatus: 409,
            errorCode: "conflict",
            ["conflict"],
            Now));
        Assert.Equal(
            OutboxOperationStatus.Pending,
            Assert.Single(await store.GetOperationsAsync(OwnerId)).Status);
    }

    [Fact]
    public async Task Retry_Conflict_ReturnsNullAndKeepsRow()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var conflict = await EnqueueConflictAsync(store, "key-1");

        Assert.Null(await store.RetryAsync(OwnerId, conflict.Id, Now.AddMinutes(1)));

        var operation = Assert.Single(await store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Conflict, operation.Status);
        Assert.NotNull(operation.Conflict);
    }

    [Fact]
    public async Task Delete_Conflict_RemovesRow()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var conflict = await EnqueueConflictAsync(store, "key-1");

        var deleted = await store.DeleteAsync(OwnerId, conflict.Id);

        Assert.NotNull(deleted);
        Assert.Equal(OutboxOperationStatus.Conflict, deleted!.Status);
        Assert.Empty(await store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task CountUnsent_WithConflict_CountsIt()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        await EnqueueConflictAsync(store, "key-1");
        await store.EnqueueAsync(
            OwnerId,
            FavoriteRequest(BarberId, true, "key-2"),
            Now);

        Assert.Equal(2, await store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task RecoverInFlight_Conflict_StaysConflict()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var conflict = await EnqueueConflictAsync(store, "key-1");

        Assert.Equal(0, await store.RecoverInFlightAsync(Now.AddDays(1)));

        var operation = Assert.Single(await store.GetOperationsAsync(OwnerId));

        Assert.Equal(conflict.Id, operation.Id);
        Assert.Equal(OutboxOperationStatus.Conflict, operation.Status);
        Assert.NotNull(operation.Conflict);
    }

    [Fact]
    public async Task DeleteExpiredFailed_Conflict_IsNeverExpired()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        await EnqueueConflictAsync(store, "key-1");

        Assert.Equal(0, await store.DeleteExpiredFailedAsync(Now.AddYears(1)));
        Assert.Equal(1, await store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task EnqueueCoalesced_Conflict_ReturnsExistingWithoutMerge()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var conflict = await EnqueueConflictAsync(store, "key-1");
        var originalPayload = conflict.PayloadJson;

        var again = await store.EnqueueAsync(
            OwnerId,
            Request(
                OutboxOperationKind.ReviewUpdate,
                OutboxEntityKeys.Review(ReviewId),
                new ReviewUpdatePayload(ReviewId, 5, "ещё", Now.AddHours(2)),
                "key-2"),
            Now.AddMinutes(2));

        Assert.Equal(conflict.Id, again.Id);
        Assert.Equal(OutboxOperationStatus.Conflict, again.Status);
        Assert.Equal(originalPayload, again.PayloadJson);
        Assert.Single(await store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task EnqueueCoalesced_Merge_PreservesBaseVersion()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var baseVersion = Now.AddHours(-2);
        var enqueued = await store.EnqueueAsync(
            OwnerId,
            Request(
                OutboxOperationKind.ReviewUpdate,
                OutboxEntityKeys.Review(ReviewId),
                new ReviewUpdatePayload(ReviewId, 3, "первый", baseVersion),
                "key-1"),
            Now);

        var merged = await store.EnqueueAsync(
            OwnerId,
            Request(
                OutboxOperationKind.ReviewUpdate,
                OutboxEntityKeys.Review(ReviewId),
                new ReviewUpdatePayload(ReviewId, 5, "второй", Now.AddHours(1)),
                "key-2"),
            Now.AddMinutes(1));

        Assert.Equal(enqueued.Id, merged.Id);

        var payload = JsonSerializer.Deserialize<ReviewUpdatePayload>(
            merged.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal(5, payload!.Rating);
        Assert.Equal("второй", payload.Text);
        Assert.Equal(baseVersion, payload.ExpectedUpdatedAt);
    }

    [Fact]
    public async Task EnqueueReviewDelete_ConflictUpdate_IsKept()
    {
        var store = new SqliteOutboxStore(_databasePath, new FixedTimeProvider(Now));
        var conflict = await EnqueueConflictAsync(store, "key-1");

        var delete = await store.EnqueueAsync(
            OwnerId,
            Request(
                OutboxOperationKind.ReviewDelete,
                OutboxEntityKeys.Review(ReviewId),
                new ReviewDeletePayload(ReviewId, Now.AddHours(1)),
                "key-2"),
            Now.AddMinutes(1));

        var operations = await store.GetOperationsAsync(OwnerId);

        Assert.Equal(2, operations.Count);
        Assert.Contains(operations, operation => operation.Id == conflict.Id
            && operation.Status == OutboxOperationStatus.Conflict);
        Assert.Contains(operations, operation => operation.Id == delete.Id
            && operation.Kind == OutboxOperationKind.ReviewDelete);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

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

    private static OutboxEnqueueRequest FavoriteRequest(Guid barberId, bool isFavorite, string key) =>
        Request(
            OutboxOperationKind.FavoriteSet,
            OutboxEntityKeys.Barber(barberId),
            new FavoriteSetPayload(barberId, isFavorite),
            key);

    private static OutboxEnqueueRequest BookingCancelRequest(string key) =>
        Request(
            OutboxOperationKind.BookingCancel,
            OutboxEntityKeys.Booking(BookingId),
            new BookingCancelPayload(BookingId),
            key);

    private static OutboxEnqueueRequest MessageRequest(Guid requestId, string body, string key) =>
        Request(
            OutboxOperationKind.SupportMessageSend,
            OutboxEntityKeys.SupportRequest(requestId),
            new SupportMessageSendPayload(requestId, body),
            key);

    private static OutboxEnqueueRequest Request(
        OutboxOperationKind kind,
        string entityKey,
        object payload,
        string key) =>
        new(
            kind,
            entityKey,
            JsonSerializer.Serialize(payload, ApiJson.Options),
            key);

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqliteConnection(DirectConnectionString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private async Task<long> CountRowsAsync()
    {
        await using var connection = new SqliteConnection(DirectConnectionString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM outbox_operation;";

        var result = await command.ExecuteScalarAsync();

        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private static async Task<OutboxOperation> EnqueueConflictAsync(
        SqliteOutboxStore store,
        string key)
    {
        var enqueued = await store.EnqueueAsync(
            OwnerId,
            Request(
                OutboxOperationKind.ReviewUpdate,
                OutboxEntityKeys.Review(ReviewId),
                new ReviewUpdatePayload(ReviewId, 4, "старое", Now.AddHours(-1)),
                key),
            Now);

        await store.ClaimAsync(OwnerId, enqueued.Id, Now);

        var marked = await store.MarkConflictAsync(
            OwnerId,
            enqueued.Id,
            new OutboxConflict(
                "review.update.concurrencyConflict",
                "reviews",
                ReviewId,
                Now.AddHours(1),
                false,
                "{}"),
            httpStatus: 409,
            errorCode: "review.update.concurrencyConflict",
            ["review.update.concurrencyConflict"],
            Now.AddMinutes(1));

        Assert.NotNull(marked);

        return marked!;
    }

    private async Task CreateV1DatabaseAsync(bool withLastErrorCodes = true)
    {
        var errorColumns = withLastErrorCodes
            ? "            last_error_code   TEXT NULL,\n            last_error_codes  TEXT NULL,"
            : "            last_error_code   TEXT NULL,";

        await ExecuteDirectAsync($"""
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
            {errorColumns}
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
    }

    private async Task InsertV1RowAsync(
        long seq,
        Guid id,
        Guid ownerId,
        string kind,
        string entityKey,
        string payload,
        string idempotencyKey,
        string status,
        int attempts,
        DateTimeOffset now,
        bool withLastErrorCodes = true)
    {
        var errorColumns = withLastErrorCodes
            ? ", last_error_code, last_error_codes"
            : ", last_error_code";
        var errorValues = withLastErrorCodes
            ? ", $code, $codes"
            : ", $code";

        await ExecuteDirectAsync(
            $"""
            INSERT INTO outbox_operation (
                seq, id, owner_id, kind, entity_key, payload, payload_version,
                idempotency_key, status, attempts, created_at, updated_at{errorColumns})
            VALUES (
                $seq, $id, $owner, $kind, $entity, $payload, 1,
                $key, $status, $attempts, $now, $now{errorValues});
            """,
            command =>
            {
                command.Parameters.AddWithValue("$seq", seq);
                command.Parameters.AddWithValue("$id", id.ToString("N", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue("$owner", ownerId.ToString("N", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue("$kind", kind);
                command.Parameters.AddWithValue("$entity", entityKey);
                command.Parameters.AddWithValue("$payload", payload);
                command.Parameters.AddWithValue("$key", idempotencyKey);
                command.Parameters.AddWithValue("$status", status);
                command.Parameters.AddWithValue("$attempts", attempts);
                command.Parameters.AddWithValue("$now", Moment(now));
                command.Parameters.AddWithValue("$code", DBNull.Value);

                if (withLastErrorCodes)
                {
                    command.Parameters.AddWithValue("$codes", DBNull.Value);
                }
            });
    }

    private async Task ExecuteDirectAsync(
        string sql,
        Action<SqliteCommand>? bind = null)
    {
        await using var connection = new SqliteConnection(DirectConnectionString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        bind?.Invoke(command);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<string?> ScalarStringAsync(string sql)
    {
        await using var connection = new SqliteConnection(DirectConnectionString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        var result = await command.ExecuteScalarAsync();

        return result is null or DBNull
            ? null
            : Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    private async Task<long> ScalarLongAsync(string sql)
    {
        await using var connection = new SqliteConnection(DirectConnectionString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        var result = await command.ExecuteScalarAsync();

        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private async Task<IReadOnlyList<string>> QueryStringsAsync(string sql)
    {
        await using var connection = new SqliteConnection(DirectConnectionString());
        await connection.OpenAsync();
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

    private async Task<bool> ColumnExistsAsync(string column) =>
        (await QueryStringsAsync("SELECT name FROM pragma_table_info('outbox_operation');"))
            .Contains(column, StringComparer.Ordinal);

    private static string Moment(DateTimeOffset moment) =>
        moment.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private string DirectConnectionString() => new SqliteConnectionStringBuilder
    {
        DataSource = _databasePath,
        Pooling = false,
    }.ToString();

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
