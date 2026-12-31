using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Резолвер конфликтов: <c>RetryMine</c>, <c>EditAndRetry</c>, запрет для отмены брони,
/// сохранение ключа/идентификатора/порядка, события и отказ при ошибке хранилища.
/// </summary>
public sealed class OutboxConflictResolverTests
{
    private static readonly Guid OwnerId = Guid.Parse("9e810000-0000-4000-8000-0000000000a1");
    private static readonly Guid ReviewId = Guid.Parse("9e810000-0000-4000-8000-0000000000c1");
    private static readonly Guid OtherReviewId = Guid.Parse("9e810000-0000-4000-8000-0000000000c2");
    private static readonly Guid BookingId = Guid.Parse("9e810000-0000-4000-8000-0000000000d1");
    private static readonly Guid BarberId = Guid.Parse("9e810000-0000-4000-8000-0000000000b1");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset BaseVersion = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ServerVersion = new(2026, 12, 1, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task RetryMineAsync_ReviewUpdate_SetsServerVersionAndNotifiesRetrying()
    {
        var harness = new Harness();
        var conflict = await harness.ConflictAsync(
            OutboxOperations.UpdateReview(ReviewId, 4, "моё", BaseVersion));

        var resolved = await harness.Resolver.RetryMineAsync(conflict.Id);

        Assert.True(resolved);

        var operation = await harness.SingleAsync();
        var payload = Payload<ReviewUpdatePayload>(operation);

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Null(operation.Conflict);
        Assert.Equal(ServerVersion, payload.ExpectedUpdatedAt);
        Assert.Equal(4, payload.Rating);
        Assert.Equal("моё", payload.Text);
        Assert.Equal(conflict.IdempotencyKey, operation.IdempotencyKey);
        Assert.Equal(conflict.Kind, operation.Kind);
        Assert.Equal(conflict.EntityKey, operation.EntityKey);
        Assert.Equal(conflict.Attempts, operation.Attempts);
        Assert.Equal(conflict.Id, operation.Id);

        var change = Assert.Single(harness.Changes);

        Assert.Equal(OutboxChangeKind.Retrying, change.Kind);
        Assert.Equal(operation.Id, change.Operation.Id);
        Assert.Equal(new[] { OutboxSyncTrigger.ManualRetry }, harness.Sync.Triggers);
    }

    [Fact]
    public async Task RetryMineAsync_ReviewDelete_SetsServerVersion()
    {
        var harness = new Harness();
        var conflict = await harness.ConflictAsync(
            OutboxOperations.DeleteReview(ReviewId, BaseVersion));

        Assert.True(await harness.Resolver.RetryMineAsync(conflict.Id));

        var operation = await harness.SingleAsync();
        var payload = Payload<ReviewDeletePayload>(operation);

        Assert.Equal(ServerVersion, payload.ExpectedUpdatedAt);
        Assert.Equal(ReviewId, payload.ReviewId);
        Assert.Equal(conflict.IdempotencyKey, operation.IdempotencyKey);
    }

    [Fact]
    public async Task RetryMineAsync_ProfileUpdate_SetsServerVersion()
    {
        var harness = new Harness();
        var conflict = await harness.ConflictAsync(
            OutboxOperations.UpdateProfile(
                "Анна",
                "Клиентова",
                "+79991234567",
                BaseVersion,
                "new_tg",
                "new_max"));

        Assert.True(await harness.Resolver.RetryMineAsync(conflict.Id));

        var operation = await harness.SingleAsync();
        var payload = Payload<ProfileUpdatePayload>(operation);

        Assert.Equal(ServerVersion, payload.ExpectedUpdatedAt);
        Assert.Equal("Анна", payload.FirstName);
        Assert.Equal("new_tg", payload.TelegramUsername);
        Assert.Equal("new_max", payload.MaxUsername);
        Assert.Equal(conflict.IdempotencyKey, operation.IdempotencyKey);
    }

    [Fact]
    public async Task RetryMineAsync_BookingCancel_ReturnsFalseAndKeepsConflict()
    {
        var harness = new Harness();
        var conflict = await harness.ConflictAsync(OutboxOperations.CancelBooking(BookingId));

        var resolved = await harness.Resolver.RetryMineAsync(conflict.Id);

        Assert.False(resolved);

        var operation = await harness.SingleAsync();

        Assert.Equal(OutboxOperationStatus.Conflict, operation.Status);
        Assert.NotNull(operation.Conflict);
        Assert.Empty(harness.Changes);
        Assert.Empty(harness.Sync.Triggers);
    }

    [Fact]
    public async Task RetryMineAsync_PendingOperation_ReturnsFalse()
    {
        var harness = new Harness();
        var enqueued = await harness.Store.EnqueueAsync(
            OwnerId,
            OutboxOperations.UpdateReview(ReviewId, 4, "моё", BaseVersion)
                with { IdempotencyKey = "key-1" },
            Now);

        var resolved = await harness.Resolver.RetryMineAsync(enqueued.Id);

        Assert.False(resolved);
        Assert.Equal(OutboxOperationStatus.Pending, (await harness.SingleAsync()).Status);
        Assert.Empty(harness.Changes);
        Assert.Empty(harness.Sync.Triggers);
    }

    [Fact]
    public async Task RetryMineAsync_ConflictWithoutCurrentVersion_ReturnsFalse()
    {
        var harness = new Harness();
        var conflict = await harness.ConflictAsync(
            OutboxOperations.UpdateReview(ReviewId, 4, "моё", BaseVersion),
            missingVersion: true);

        var resolved = await harness.Resolver.RetryMineAsync(conflict.Id);

        Assert.False(resolved);
        Assert.Equal(OutboxOperationStatus.Conflict, (await harness.SingleAsync()).Status);
        Assert.Empty(harness.Changes);
    }

    [Fact]
    public async Task RetryMineAsync_MissingOperation_ReturnsFalse()
    {
        var harness = new Harness();

        Assert.False(await harness.Resolver.RetryMineAsync(Guid.NewGuid()));
        Assert.Empty(harness.Changes);
        Assert.Empty(harness.Sync.Triggers);
    }

    [Fact]
    public async Task RetryMineAsync_NoOwner_ReturnsFalse()
    {
        var harness = new Harness();
        var conflict = await harness.ConflictAsync(
            OutboxOperations.UpdateReview(ReviewId, 4, "моё", BaseVersion));
        harness.Owner.Owner = null;

        Assert.False(await harness.Resolver.RetryMineAsync(conflict.Id));
        Assert.Equal(OutboxOperationStatus.Conflict, (await harness.SingleAsync()).Status);
    }

    [Fact]
    public async Task EditAndRetryAsync_ReviewUpdate_ReplacesFieldsAndKeepsIdentity()
    {
        var harness = new Harness();
        var conflict = await harness.ConflictAsync(
            OutboxOperations.UpdateReview(ReviewId, 4, "старое", BaseVersion));
        var request = OutboxOperations.UpdateReview(ReviewId, 2, "исправленное", BaseVersion.AddHours(1))
            with { IdempotencyKey = "screen-key-ignored" };

        var resolved = await harness.Resolver.EditAndRetryAsync(conflict.Id, request.PayloadJson);

        Assert.True(resolved);

        var operation = await harness.SingleAsync();
        var payload = Payload<ReviewUpdatePayload>(operation);

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Null(operation.Conflict);
        Assert.Equal(2, payload.Rating);
        Assert.Equal("исправленное", payload.Text);
        Assert.Equal(ServerVersion, payload.ExpectedUpdatedAt);
        Assert.Equal(conflict.IdempotencyKey, operation.IdempotencyKey);
        Assert.Equal(conflict.Kind, operation.Kind);
        Assert.Equal(conflict.EntityKey, operation.EntityKey);
        Assert.Equal(conflict.Attempts, operation.Attempts);
        Assert.Equal(conflict.Id, operation.Id);
        Assert.Equal(OutboxChangeKind.Retrying, Assert.Single(harness.Changes).Kind);
        Assert.Equal(new[] { OutboxSyncTrigger.ManualRetry }, harness.Sync.Triggers);
    }

    [Fact]
    public async Task EditAndRetryAsync_SubstitutedReviewId_ReturnsFalse()
    {
        var harness = new Harness();
        var conflict = await harness.ConflictAsync(
            OutboxOperations.UpdateReview(ReviewId, 4, "старое", BaseVersion));
        var request = OutboxOperations.UpdateReview(OtherReviewId, 5, "чужое", BaseVersion);

        var resolved = await harness.Resolver.EditAndRetryAsync(conflict.Id, request.PayloadJson);

        Assert.False(resolved);
        Assert.Equal(OutboxOperationStatus.Conflict, (await harness.SingleAsync()).Status);
        Assert.Empty(harness.Changes);
        Assert.Empty(harness.Sync.Triggers);
    }

    [Fact]
    public async Task EditAndRetryAsync_SubstitutedKind_ReturnsFalse()
    {
        var harness = new Harness();
        var conflict = await harness.ConflictAsync(
            OutboxOperations.UpdateProfile("Анна", "Клиентова", null, BaseVersion));
        var request = OutboxOperations.UpdateReview(ReviewId, 5, "чужой payload", BaseVersion);

        var resolved = await harness.Resolver.EditAndRetryAsync(conflict.Id, request.PayloadJson);

        Assert.False(resolved);
        Assert.Equal(OutboxOperationStatus.Conflict, (await harness.SingleAsync()).Status);
    }

    [Fact]
    public async Task EditAndRetryAsync_ReviewDeletePayloadForUpdateKind_ReturnsFalse()
    {
        var harness = new Harness();
        var conflict = await harness.ConflictAsync(
            OutboxOperations.UpdateReview(ReviewId, 4, "старое", BaseVersion));
        var request = OutboxOperations.DeleteReview(ReviewId, BaseVersion);

        var resolved = await harness.Resolver.EditAndRetryAsync(conflict.Id, request.PayloadJson);

        Assert.False(resolved);
        Assert.Equal(OutboxOperationStatus.Conflict, (await harness.SingleAsync()).Status);
    }

    [Fact]
    public async Task EditAndRetryAsync_ReviewUpdatePayloadForDeleteKind_ReturnsFalse()
    {
        var harness = new Harness();
        var conflict = await harness.ConflictAsync(
            OutboxOperations.DeleteReview(ReviewId, BaseVersion));
        var request = OutboxOperations.UpdateReview(ReviewId, 5, "чужое", BaseVersion);

        var resolved = await harness.Resolver.EditAndRetryAsync(conflict.Id, request.PayloadJson);

        Assert.False(resolved);
        Assert.Equal(OutboxOperationStatus.Conflict, (await harness.SingleAsync()).Status);
    }

    [Fact]
    public async Task EditAndRetryAsync_BookingCancel_ReturnsFalse()
    {
        var harness = new Harness();
        var conflict = await harness.ConflictAsync(OutboxOperations.CancelBooking(BookingId));
        var request = OutboxOperations.CancelBooking(BookingId);

        Assert.False(await harness.Resolver.EditAndRetryAsync(conflict.Id, request.PayloadJson));
        Assert.Equal(OutboxOperationStatus.Conflict, (await harness.SingleAsync()).Status);
        Assert.Empty(harness.Changes);
    }

    [Fact]
    public async Task EditAndRetryAsync_MalformedPayload_ReturnsFalse()
    {
        var harness = new Harness();
        var conflict = await harness.ConflictAsync(
            OutboxOperations.UpdateReview(ReviewId, 4, "старое", BaseVersion));

        Assert.False(await harness.Resolver.EditAndRetryAsync(conflict.Id, "{not json"));
        Assert.Equal(OutboxOperationStatus.Conflict, (await harness.SingleAsync()).Status);
    }

    [Fact]
    public async Task RetryMineAsync_StorageFailure_ReturnsFalse()
    {
        var payload = JsonSerializer.Serialize(
            new ReviewUpdatePayload(ReviewId, 5, "моё"),
            ApiJson.Options);
        var conflict = new OutboxConflict(
            "review.update.concurrencyConflict",
            "reviews",
            ReviewId,
            ServerVersion,
            false,
            "{}");
        var operation = new OutboxOperation(
            Guid.NewGuid(),
            OwnerId,
            OutboxOperationKind.ReviewUpdate,
            OutboxEntityKeys.Review(ReviewId),
            payload,
            "key-1",
            OutboxOperationStatus.Conflict,
            1,
            Now,
            Now,
            null,
            409,
            "review.update.concurrencyConflict",
            ["review.update.concurrencyConflict"],
            conflict);
        var resolver = new OutboxConflictResolver(
            new ThrowingResolveStore(operation),
            new FixedOwnerProvider(OwnerId),
            new OutboxEvents(),
            new FakeSync(),
            new FixedTimeProvider(Now));

        Assert.False(await resolver.RetryMineAsync(operation.Id));
    }

    [Fact]
    public async Task RetryMineAsync_OtherRows_KeepTheirOrder()
    {
        var harness = new Harness();
        var conflict = await harness.ConflictAsync(
            OutboxOperations.UpdateReview(ReviewId, 4, "моё", BaseVersion));
        var favorite = await harness.Store.EnqueueAsync(
            OwnerId,
            OutboxOperations.SetFavorite(BarberId, true) with { IdempotencyKey = "key-2" },
            Now);

        Assert.True(await harness.Resolver.RetryMineAsync(conflict.Id));

        var operations = await harness.Store.GetOperationsAsync(OwnerId);

        Assert.Equal(new[] { conflict.Id, favorite.Id }, operations.Select(operation => operation.Id));
    }

    private static T Payload<T>(OutboxOperation operation)
        where T : class
    {
        var payload = JsonSerializer.Deserialize<T>(operation.PayloadJson, ApiJson.Options);

        Assert.NotNull(payload);

        return payload;
    }

    private sealed class Harness
    {
        public Harness()
        {
            Events.Changed += (_, args) => Changes.Add(args);
            Resolver = new OutboxConflictResolver(
                Store,
                Owner,
                Events,
                Sync,
                Clock);
        }

        public InMemoryOutboxStore Store { get; } = new();

        public FixedOwnerProvider Owner { get; } = new(OwnerId);

        public OutboxEvents Events { get; } = new();

        public List<OutboxChangedEventArgs> Changes { get; } = [];

        public FakeSync Sync { get; } = new();

        public FixedTimeProvider Clock { get; } = new(Now);

        public OutboxConflictResolver Resolver { get; }

        public async Task<OutboxOperation> ConflictAsync(
            OutboxEnqueueRequest request,
            DateTimeOffset? currentUpdatedAt = null,
            bool missingVersion = false)
        {
            var enqueued = await Store.EnqueueAsync(
                OwnerId,
                request with { IdempotencyKey = "key-" + Guid.NewGuid().ToString("N") },
                Now);
            await Store.ClaimAsync(OwnerId, enqueued.Id, Now);

            var marked = await Store.MarkConflictAsync(
                OwnerId,
                enqueued.Id,
                ConflictFor(enqueued, missingVersion ? null : currentUpdatedAt ?? ServerVersion),
                httpStatus: 409,
                errorCode: ConflictCode(enqueued.Kind),
                [ConflictCode(enqueued.Kind)],
                Now.AddMinutes(1));

            Assert.NotNull(marked);

            return marked!;
        }

        public async Task<OutboxOperation> SingleAsync() =>
            Assert.Single(await Store.GetOperationsAsync(OwnerId));
    }

    private static OutboxConflict ConflictFor(
        OutboxOperation operation,
        DateTimeOffset? currentUpdatedAt) =>
        new(
            ConflictCode(operation.Kind),
            operation.Kind switch
            {
                OutboxOperationKind.ProfileUpdate => "profile",
                OutboxOperationKind.BookingCancel => "bookings",
                _ => "reviews",
            },
            operation.Kind switch
            {
                OutboxOperationKind.ProfileUpdate => OwnerId,
                OutboxOperationKind.BookingCancel => BookingId,
                _ => ReviewId,
            },
            currentUpdatedAt,
            false,
            "{}");

    private static string ConflictCode(OutboxOperationKind kind) => kind switch
    {
        OutboxOperationKind.ReviewUpdate => "review.update.concurrencyConflict",
        OutboxOperationKind.ReviewDelete => "review.delete.concurrencyConflict",
        OutboxOperationKind.ProfileUpdate => "user.update.concurrencyConflict",
        OutboxOperationKind.BookingCancel => "booking.cancel.invalidStatus",
        _ => "conflict",
    };

    private sealed class FixedOwnerProvider(Guid? owner) : IOutboxOwnerProvider
    {
        public Guid? Owner { get; set; } = owner;

        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Owner);
    }

    private sealed class FakeSync : IOutboxSync
    {
        public List<OutboxSyncTrigger> Triggers { get; } = [];

        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default)
        {
            Triggers.Add(trigger);

            return Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));
        }

        public void RequestSync(OutboxSyncTrigger trigger) => Triggers.Add(trigger);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>
    /// Хранилище, которое отдаёт строку, но падает при записи разрешения.
    /// </summary>
    private sealed class ThrowingResolveStore(OutboxOperation operation) : IOutboxStore
    {
        public Task<OutboxOperation> EnqueueAsync(
            Guid ownerId,
            OutboxEnqueueRequest request,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            Guid ownerId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            Guid ownerId,
            OutboxOperationKind kind,
            string? entityKey = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<OutboxOperation?> GetOperationAsync(
            Guid ownerId,
            Guid operationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<OutboxOperation?>(operation);

        public Task<OutboxOperation?> RetryAsync(
            Guid ownerId,
            Guid operationId,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<OutboxOperation?> DeleteAsync(
            Guid ownerId,
            Guid operationId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<OutboxOperation>> ClearOwnerAsync(
            Guid ownerId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<int> CountUnsentAsync(
            Guid ownerId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<int> RecoverInFlightAsync(
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<int> DeleteExpiredFailedAsync(
            DateTimeOffset olderThan,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<OutboxOperation?> ClaimAsync(
            Guid ownerId,
            Guid operationId,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<OutboxOperation?> CompleteAsync(
            Guid ownerId,
            Guid operationId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<OutboxOperation?> MarkAsync(
            Guid ownerId,
            Guid operationId,
            OutboxOperationStatus status,
            int? httpStatus,
            string? errorCode,
            IReadOnlyList<string> errorCodes,
            DateTimeOffset? nextAttemptAt,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<OutboxOperation?> MarkConflictAsync(
            Guid ownerId,
            Guid operationId,
            OutboxConflict conflict,
            int? httpStatus,
            string? errorCode,
            IReadOnlyList<string> errorCodes,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<OutboxOperation?> ResolveConflictAsync(
            Guid ownerId,
            Guid operationId,
            string payloadJson,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            throw new OutboxStorageException("Хранилище недоступно.");

        public Task<OutboxOperation?> CompleteWithReceiptAsync(
            Guid ownerId,
            Guid operationId,
            OutboxOperationKind kind,
            string entityKey,
            Guid? bookingId,
            DateTimeOffset completedAt,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<int> DeleteExpiredReceiptsAsync(
            Guid ownerId,
            DateTimeOffset seenCutoff,
            DateTimeOffset anyCutoff,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<OutboxReceipt>> GetReceiptsAsync(
            Guid ownerId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> MarkReceiptSeenAsync(
            Guid ownerId,
            Guid operationId,
            DateTimeOffset seenAt,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<int> ClearReceiptsAsync(
            Guid ownerId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task SetMetaAsync(
            string key,
            string value,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string?> GetMetaAsync(
            string key,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
