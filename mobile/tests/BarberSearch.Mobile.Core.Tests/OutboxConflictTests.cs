using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Статус <c>Conflict</c> и снимок конфликта: публичные типы, переходы хранилища и
/// блокировка сущности до решения человека.
/// </summary>
public sealed class OutboxConflictTests
{
    private static readonly Guid OwnerId = Guid.Parse("9e800000-0000-4000-8000-0000000000a1");
    private static readonly Guid ReviewId = Guid.Parse("9e800000-0000-4000-8000-0000000000c1");
    private static readonly Guid BookingId = Guid.Parse("9e800000-0000-4000-8000-0000000000d1");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ServerVersion = new(2026, 12, 1, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public void OutboxOperationStatus_Conflict_IsThree()
    {
        Assert.Equal(3, (int)OutboxOperationStatus.Conflict);
    }

    [Fact]
    public void OutboxSyncResult_WithoutConflictCount_DefaultsToZero()
    {
        var result = new OutboxSyncResult(false, false, 1, 0, 2);

        Assert.Equal(0, result.ConflictCount);
    }

    [Fact]
    public void OutboxOperation_WithConflict_KeepsSnapshot()
    {
        var conflict = Conflict(OutboxOperationKind.ProfileUpdate, "user.update.concurrencyConflict");
        var operation = Operation(
            OutboxOperationKind.ProfileUpdate,
            OutboxEntityKeys.Profile,
            "",
            OutboxOperationStatus.Conflict,
            conflict);

        Assert.Same(conflict, operation.Conflict);
        Assert.Equal(ServerVersion, operation.Conflict!.CurrentUpdatedAt);
    }

    [Fact]
    public async Task MarkConflict_NotInFlight_ReturnsNullAndKeepsPending()
    {
        var store = new InMemoryOutboxStore();
        var enqueued = await store.EnqueueAsync(
            OwnerId,
            OutboxOperations.UpdateProfile("Анна", "Клиентова", null, ServerVersion)
                with { IdempotencyKey = "key-1" },
            Now);

        var marked = await store.MarkConflictAsync(
            OwnerId,
            enqueued.Id,
            Conflict(OutboxOperationKind.ProfileUpdate, "user.update.concurrencyConflict"),
            httpStatus: 409,
            errorCode: "user.update.concurrencyConflict",
            ["user.update.concurrencyConflict"],
            Now);

        Assert.Null(marked);

        var operation = Assert.Single(await store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Null(operation.Conflict);
    }

    [Fact]
    public async Task MarkConflict_InFlight_StoresSnapshotAndClearsPause()
    {
        var store = new InMemoryOutboxStore();
        var enqueued = await EnqueueReviewUpdateAsync(store);

        await ClaimAsync(store, enqueued.Id);

        var conflict = Conflict(OutboxOperationKind.ReviewUpdate, "review.update.concurrencyConflict");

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
        Assert.Equal(409, marked.LastHttpStatus);
        Assert.Equal("review.update.concurrencyConflict", marked.LastErrorCode);
        Assert.Equal(conflict, marked.Conflict);
        Assert.Null(marked.NextAttemptAt);
        Assert.Equal(1, marked.Attempts);
    }

    [Fact]
    public async Task Retry_Conflict_ReturnsNullAndKeepsSnapshot()
    {
        var store = new InMemoryOutboxStore();
        var conflict = await ConflictAsync(
            store,
            OutboxOperations.UpdateReview(ReviewId, 5, "новый", ServerVersion) with { IdempotencyKey = "key-1" });

        var retried = await store.RetryAsync(OwnerId, conflict.Id, Now.AddMinutes(1));

        Assert.Null(retried);

        var operation = Assert.Single(await store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Conflict, operation.Status);
        Assert.NotNull(operation.Conflict);
    }

    [Fact]
    public async Task Delete_Conflict_RemovesRowAndReturnsSnapshot()
    {
        var store = new InMemoryOutboxStore();
        var conflict = await ConflictAsync(
            store,
            OutboxOperations.UpdateReview(ReviewId, 5, "новый", ServerVersion) with { IdempotencyKey = "key-1" });

        var deleted = await store.DeleteAsync(OwnerId, conflict.Id);

        Assert.NotNull(deleted);
        Assert.Equal(OutboxOperationStatus.Conflict, deleted!.Status);
        Assert.NotNull(deleted.Conflict);
        Assert.Empty(await store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task CountUnsent_WithConflict_IncludesRow()
    {
        var store = new InMemoryOutboxStore();
        await ConflictAsync(
            store,
            OutboxOperations.UpdateReview(ReviewId, 5, "новый", ServerVersion) with { IdempotencyKey = "key-1" });
        await store.EnqueueAsync(
            OwnerId,
            OutboxOperations.SetFavorite(Guid.NewGuid(), true) with { IdempotencyKey = "key-2" },
            Now);

        Assert.Equal(2, await store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task RecoverInFlight_WithConflict_KeepsConflictUntouched()
    {
        var store = new InMemoryOutboxStore();
        var conflict = await ConflictAsync(
            store,
            OutboxOperations.UpdateReview(ReviewId, 5, "новый", ServerVersion) with { IdempotencyKey = "key-1" });

        var recovered = await store.RecoverInFlightAsync(Now.AddMinutes(5));

        Assert.Equal(0, recovered);

        var operation = Assert.Single(await store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Conflict, operation.Status);
        Assert.Equal(conflict.Id, operation.Id);
        Assert.NotNull(operation.Conflict);
    }

    [Fact]
    public async Task DeleteExpiredFailed_WithConflict_KeepsConflict()
    {
        var store = new InMemoryOutboxStore();
        await ConflictAsync(
            store,
            OutboxOperations.UpdateReview(ReviewId, 5, "новый", ServerVersion) with { IdempotencyKey = "key-1" });

        var deleted = await store.DeleteExpiredFailedAsync(Now.AddDays(30));

        Assert.Equal(0, deleted);
        Assert.Equal(1, await store.CountUnsentAsync(OwnerId));
        Assert.Equal(
            OutboxOperationStatus.Conflict,
            Assert.Single(await store.GetOperationsAsync(OwnerId)).Status);
    }

    [Fact]
    public async Task EnqueueCoalesced_WhenConflictExists_ReturnsExistingWithoutMerge()
    {
        var store = new InMemoryOutboxStore();
        var enqueued = await EnqueueReviewUpdateAsync(store);
        await ClaimAsync(store, enqueued.Id);
        await store.MarkConflictAsync(
            OwnerId,
            enqueued.Id,
            Conflict(OutboxOperationKind.ReviewUpdate, "review.update.concurrencyConflict"),
            httpStatus: 409,
            errorCode: "review.update.concurrencyConflict",
            ["review.update.concurrencyConflict"],
            Now.AddMinutes(1));

        var again = await store.EnqueueAsync(
            OwnerId,
            OutboxOperations.UpdateReview(ReviewId, 5, "ещё", ServerVersion.AddHours(1))
                with { IdempotencyKey = "key-2" },
            Now.AddMinutes(2));

        Assert.Equal(enqueued.Id, again.Id);
        Assert.Equal(OutboxOperationStatus.Conflict, again.Status);
        Assert.Equal(enqueued.PayloadJson, again.PayloadJson);
        Assert.Single(await store.GetOperationsAsync(OwnerId));
    }

    [Fact]
    public async Task EnqueueCoalesced_MergesFieldsButKeepsBaseVersion()
    {
        var store = new InMemoryOutboxStore();
        var enqueued = await store.EnqueueAsync(
            OwnerId,
            OutboxOperations.UpdateReview(ReviewId, 3, "первый", ServerVersion)
                with { IdempotencyKey = "key-1" },
            Now);

        var merged = await store.EnqueueAsync(
            OwnerId,
            OutboxOperations.UpdateReview(ReviewId, 5, "второй", ServerVersion.AddHours(1))
                with { IdempotencyKey = "key-2" },
            Now.AddMinutes(1));

        Assert.Equal(enqueued.Id, merged.Id);

        var payload = JsonSerializer.Deserialize<ReviewUpdatePayload>(
            merged.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal(5, payload!.Rating);
        Assert.Equal("второй", payload.Text);
        Assert.Equal(ServerVersion, payload.ExpectedUpdatedAt);
    }

    [Fact]
    public async Task EnqueueReviewDelete_WhenUpdateConflict_DoesNotDeleteConflict()
    {
        var store = new InMemoryOutboxStore();
        var update = await EnqueueReviewUpdateAsync(store);
        await ClaimAsync(store, update.Id);
        await store.MarkConflictAsync(
            OwnerId,
            update.Id,
            Conflict(OutboxOperationKind.ReviewUpdate, "review.update.concurrencyConflict"),
            httpStatus: 409,
            errorCode: "review.update.concurrencyConflict",
            ["review.update.concurrencyConflict"],
            Now.AddMinutes(1));

        var delete = await store.EnqueueAsync(
            OwnerId,
            OutboxOperations.DeleteReview(ReviewId, ServerVersion) with { IdempotencyKey = "key-2" },
            Now.AddMinutes(2));

        var operations = await store.GetOperationsAsync(OwnerId);

        Assert.Equal(2, operations.Count);
        Assert.Contains(operations, operation => operation.Id == update.Id
            && operation.Status == OutboxOperationStatus.Conflict);
        Assert.Contains(operations, operation => operation.Id == delete.Id
            && operation.Kind == OutboxOperationKind.ReviewDelete);
    }

    [Fact]
    public async Task ResolveConflict_ReturnsPendingAndClearsSnapshot()
    {
        var store = new InMemoryOutboxStore();
        var enqueued = await EnqueueReviewUpdateAsync(store);
        await ClaimAsync(store, enqueued.Id);
        await store.MarkConflictAsync(
            OwnerId,
            enqueued.Id,
            Conflict(OutboxOperationKind.ReviewUpdate, "review.update.concurrencyConflict"),
            httpStatus: 409,
            errorCode: "review.update.concurrencyConflict",
            ["review.update.concurrencyConflict"],
            Now.AddMinutes(1));

        var payload = OutboxOperations.UpdateReview(ReviewId, 5, "новый", ServerVersion)
            with { IdempotencyKey = "ignored" };
        var resolved = await store.ResolveConflictAsync(
            OwnerId,
            enqueued.Id,
            payload.PayloadJson,
            Now.AddMinutes(2));

        Assert.NotNull(resolved);
        Assert.Equal(OutboxOperationStatus.Pending, resolved!.Status);
        Assert.Null(resolved.Conflict);
        Assert.Null(resolved.LastHttpStatus);
        Assert.Null(resolved.LastErrorCode);
        Assert.Empty(resolved.LastErrorCodes);
        Assert.Null(resolved.NextAttemptAt);
        Assert.Equal(enqueued.Id, resolved.Id);
        Assert.Equal(enqueued.IdempotencyKey, resolved.IdempotencyKey);
        Assert.Equal(enqueued.Kind, resolved.Kind);
        Assert.Equal(enqueued.EntityKey, resolved.EntityKey);
        Assert.Equal(1, resolved.Attempts);
        Assert.Equal(payload.PayloadJson, resolved.PayloadJson);
    }

    private static OutboxOperation Operation(
        OutboxOperationKind kind,
        string entityKey,
        string payloadJson,
        OutboxOperationStatus status,
        OutboxConflict? conflict = null) =>
        new(
            Guid.NewGuid(),
            OwnerId,
            kind,
            entityKey,
            payloadJson,
            "key",
            status,
            1,
            Now,
            Now,
            null,
            null,
            null,
            [],
            conflict);

    private static OutboxConflict Conflict(
        OutboxOperationKind kind,
        string code) =>
        new(
            code,
            kind == OutboxOperationKind.ProfileUpdate ? "profile" : "reviews",
            kind == OutboxOperationKind.ProfileUpdate ? OwnerId : ReviewId,
            ServerVersion,
            false,
            "{}");

    private static async Task<OutboxOperation> EnqueueReviewUpdateAsync(InMemoryOutboxStore store)
    {
        var enqueued = await store.EnqueueAsync(
            OwnerId,
            OutboxOperations.UpdateReview(ReviewId, 4, "правка", ServerVersion)
                with { IdempotencyKey = "key-1" },
            Now);

        return enqueued;
    }

    private static async Task<OutboxOperation> ConflictAsync(
        InMemoryOutboxStore store,
        OutboxEnqueueRequest request)
    {
        var enqueued = await store.EnqueueAsync(OwnerId, request, Now);

        await ClaimAsync(store, enqueued.Id);

        var marked = await store.MarkConflictAsync(
            OwnerId,
            enqueued.Id,
            Conflict(OutboxOperationKind.ReviewUpdate, "review.update.concurrencyConflict"),
            httpStatus: 409,
            errorCode: "review.update.concurrencyConflict",
            ["review.update.concurrencyConflict"],
            Now.AddMinutes(1));

        Assert.NotNull(marked);

        return marked!;
    }

    private static Task<OutboxOperation?> ClaimAsync(InMemoryOutboxStore store, Guid operationId) =>
        store.ClaimAsync(OwnerId, operationId, Now);
}
