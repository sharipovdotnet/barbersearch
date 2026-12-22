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
        await ExecuteAsync("UPDATE outbox_meta SET value = '2' WHERE key = 'schema_version';");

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
