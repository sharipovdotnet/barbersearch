using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Сервис очереди: ключ, слияние, дедупликация, повторы, удаление, владелец и события.
/// </summary>
/// <remarks>
/// Хранилище в памяти: проверяются правила сервиса, а не SQLite. Синхронизация подменена —
/// она лишь должна получить правильный триггер; сам движок проверяется отдельно.
/// </remarks>
public sealed class OutboxServiceTests
{
    private static readonly Guid OwnerId = Guid.Parse("9f000000-0000-4000-8000-000000000001");
    private static readonly Guid OtherOwnerId = Guid.Parse("9f000000-0000-4000-8000-000000000002");
    private static readonly Guid BarberId = Guid.Parse("9f000000-0000-4000-8000-0000000000b1");
    private static readonly Guid OtherBarberId = Guid.Parse("9f000000-0000-4000-8000-0000000000b2");
    private static readonly Guid ReviewId = Guid.Parse("9f000000-0000-4000-8000-0000000000c1");
    private static readonly Guid BookingId = Guid.Parse("9f000000-0000-4000-8000-0000000000d1");
    private static readonly Guid SupportRequestId = Guid.Parse("9f000000-0000-4000-8000-0000000000e1");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly LocalDatabaseKey TestKey = new(
        "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=",
        Convert.FromBase64String("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8="));

    [Fact]
    public async Task EnqueueAsync_NewOperation_GeneratesKeyAndRequestsSync()
    {
        var harness = new Harness();

        var result = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberId, true));

        Assert.Equal(OutboxOperationOutcome.Enqueued, result.Outcome);
        Assert.NotNull(result.Operation);

        var operation = result.Operation!;

        Assert.Equal(OwnerId, operation.OwnerId);
        Assert.Equal(OutboxOperationKind.FavoriteSet, operation.Kind);
        Assert.Equal(OutboxEntityKeys.Barber(BarberId), operation.EntityKey);
        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Equal(0, operation.Attempts);
        Assert.True(Guid.TryParseExact(operation.IdempotencyKey, "N", out _));

        var changed = Assert.Single(harness.Changes);

        Assert.Equal(OutboxChangeKind.Enqueued, changed.Kind);
        Assert.Equal(operation.Id, changed.Operation.Id);
        Assert.Equal(new[] { OutboxSyncTrigger.Enqueue }, harness.Sync.Triggers);
    }

    [Fact]
    public async Task EnqueueAsync_ExplicitKeyTwice_ReturnsSameRow()
    {
        var harness = new Harness();
        var request = new OutboxEnqueueRequest(
            OutboxOperationKind.FavoriteSet,
            OutboxEntityKeys.Barber(BarberId),
            JsonSerializer.Serialize(
                new FavoriteSetPayload(BarberId, true),
                ApiJson.Options),
            "fixed-key");

        var first = await harness.Service.EnqueueAsync(request);
        var second = await harness.Service.EnqueueAsync(request);

        Assert.Equal(first.Operation!.Id, second.Operation!.Id);
        Assert.Equal("fixed-key", second.Operation.IdempotencyKey);
        Assert.Equal(1, await harness.Store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task EnqueueAsync_NoSession_ReturnsNoSessionWithoutEvents()
    {
        var harness = new Harness(owner: null);

        var result = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberId, true));

        Assert.Equal(OutboxOperationOutcome.NoSession, result.Outcome);
        Assert.Null(result.Operation);
        Assert.Empty(harness.Changes);
        Assert.Empty(harness.Sync.Triggers);
    }

    [Fact]
    public async Task EnqueueAsync_StorageUnavailable_ReturnsStorageUnavailableWithoutEvents()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "klipp-outbox-service-" + Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(directory);
            var blocker = Path.Combine(directory, "blocker");
            await File.WriteAllTextAsync(blocker, "not a directory");

            var store = new SqliteOutboxStore(
                new SqliteConnectionFactory(blocker, TestKey, new FixedTimeProvider(Now)),
                new FixedTimeProvider(Now));
            var events = new OutboxEvents();
            var changes = new List<OutboxChangedEventArgs>();
            events.Changed += (_, args) => changes.Add(args);
            var sync = new FakeSync();
            var service = new OutboxService(
                store,
                new FixedOwnerProvider(OwnerId),
                events,
                sync,
                new FixedTimeProvider(Now));

            var result = await service.EnqueueAsync(
                OutboxOperations.SetFavorite(BarberId, true));

            Assert.Equal(OutboxOperationOutcome.StorageUnavailable, result.Outcome);
            Assert.Null(result.Operation);
            Assert.Empty(changes);
            Assert.Empty(sync.Triggers);
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task EnqueueAsync_FavoriteTappedTwice_ReplacesPendingPayloadAndKeepsKey()
    {
        var harness = new Harness();

        var first = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberId, true));
        var second = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberId, false));

        Assert.Equal(first.Operation!.Id, second.Operation!.Id);
        Assert.Equal(first.Operation.IdempotencyKey, second.Operation.IdempotencyKey);
        Assert.Equal(1, await harness.Store.CountUnsentAsync(OwnerId));

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var payload = JsonSerializer.Deserialize<FavoriteSetPayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.False(payload.IsFavorite);
    }

    [Fact]
    public async Task EnqueueAsync_ReviewUpdateTwice_ReplacesPendingWithoutNewRow()
    {
        var harness = new Harness();

        var first = await harness.Service.EnqueueAsync(
            OutboxOperations.UpdateReview(ReviewId, 3, "первый"));
        var second = await harness.Service.EnqueueAsync(
            OutboxOperations.UpdateReview(ReviewId, 5, "второй"));

        Assert.Equal(first.Operation!.Id, second.Operation!.Id);
        Assert.Equal(first.Operation.IdempotencyKey, second.Operation.IdempotencyKey);
        Assert.Equal(1, await harness.Store.CountUnsentAsync(OwnerId));

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var payload = JsonSerializer.Deserialize<ReviewUpdatePayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal(5, payload.Rating);
        Assert.Equal("второй", payload.Text);
    }

    [Fact]
    public async Task EnqueueAsync_ProfileUpdateTwice_ReplacesPendingWithoutNewRow()
    {
        var harness = new Harness();

        var first = await harness.Service.EnqueueAsync(
            OutboxOperations.UpdateProfile(
                "Имя",
                "Фамилия",
                "+7 900 000-00-00",
                telegramUsername: "old_tg",
                maxUsername: "old_max"));
        var second = await harness.Service.EnqueueAsync(
            OutboxOperations.UpdateProfile(
                "Новое",
                "Имя",
                null,
                telegramUsername: "new_tg"));

        Assert.Equal(first.Operation!.Id, second.Operation!.Id);
        Assert.Equal(1, await harness.Store.CountUnsentAsync(OwnerId));

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));
        var payload = JsonSerializer.Deserialize<ProfileUpdatePayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal("Новое", payload.FirstName);
        Assert.Null(payload.PhoneNumber);
        Assert.Equal("new_tg", payload.TelegramUsername);
        Assert.Null(payload.MaxUsername);
    }

    [Fact]
    public async Task EnqueueAsync_OperationInFlight_AddsNewRowWithNewKey()
    {
        var harness = new Harness();

        var first = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberId, true));
        var claimed = await harness.Store.ClaimAsync(
            OwnerId,
            first.Operation!.Id,
            Now);

        Assert.NotNull(claimed);

        var second = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberId, false));

        Assert.NotEqual(first.Operation.Id, second.Operation!.Id);
        Assert.NotEqual(
            first.Operation.IdempotencyKey,
            second.Operation.IdempotencyKey);

        var operations = await harness.Store.GetOperationsAsync(OwnerId);

        Assert.Equal(2, operations.Count);
        Assert.Equal(OutboxOperationStatus.InFlight, operations[0].Status);
        Assert.Equal(OutboxOperationStatus.Pending, operations[1].Status);
    }

    [Fact]
    public async Task EnqueueAsync_OperationWithAttempts_AppendsNewRow()
    {
        var harness = new Harness();

        var first = await harness.Service.EnqueueAsync(
            OutboxOperations.UpdateReview(ReviewId, 3, "первый"));

        await harness.Store.ClaimAsync(OwnerId, first.Operation!.Id, Now);
        await harness.Store.MarkAsync(
            OwnerId,
            first.Operation.Id,
            OutboxOperationStatus.Pending,
            httpStatus: null,
            errorCode: "transport",
            ["transport"],
            Now,
            Now);

        var second = await harness.Service.EnqueueAsync(
            OutboxOperations.UpdateReview(ReviewId, 4, "второй"));

        Assert.NotEqual(first.Operation.Id, second.Operation!.Id);
        Assert.Equal(2, (await harness.Store.GetOperationsAsync(OwnerId)).Count);
    }

    [Fact]
    public async Task EnqueueAsync_ReviewDelete_ReplacesPendingReviewUpdate()
    {
        var harness = new Harness();

        var update = await harness.Service.EnqueueAsync(
            OutboxOperations.UpdateReview(ReviewId, 4, "правка"));
        var delete = await harness.Service.EnqueueAsync(
            OutboxOperations.DeleteReview(ReviewId));

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationKind.ReviewDelete, operation.Kind);
        Assert.Equal(OutboxEntityKeys.Review(ReviewId), operation.EntityKey);
        Assert.NotEqual(update.Operation!.IdempotencyKey, operation.IdempotencyKey);
        Assert.NotEqual(update.Operation.Id, delete.Operation!.Id);
    }

    [Fact]
    public async Task EnqueueAsync_ReviewDeleteAfterInFlightUpdate_PlacesDeleteAfterIt()
    {
        var harness = new Harness();

        var update = await harness.Service.EnqueueAsync(
            OutboxOperations.UpdateReview(ReviewId, 4, "правка"));
        await harness.Store.ClaimAsync(OwnerId, update.Operation!.Id, Now);

        await harness.Service.EnqueueAsync(OutboxOperations.DeleteReview(ReviewId));

        var operations = await harness.Store.GetOperationsAsync(OwnerId);

        Assert.Equal(2, operations.Count);
        Assert.Equal(OutboxOperationKind.ReviewUpdate, operations[0].Kind);
        Assert.Equal(OutboxOperationKind.ReviewDelete, operations[1].Kind);

        // Новая правка при активном удалении не создаётся: возвращается удаление.
        var again = await harness.Service.EnqueueAsync(
            OutboxOperations.UpdateReview(ReviewId, 5, "ещё правка"));

        Assert.Equal(OutboxOperationKind.ReviewDelete, again.Operation!.Kind);
        Assert.Equal(2, (await harness.Store.GetOperationsAsync(OwnerId)).Count);
    }

    [Fact]
    public async Task EnqueueAsync_SingleActiveKinds_ReturnExistingRowWithoutDuplicates()
    {
        var requests = new (OutboxOperationKind Kind, OutboxEnqueueRequest First, OutboxEnqueueRequest Second)[]
        {
            (
                OutboxOperationKind.BookingCancel,
                OutboxOperations.CancelBooking(BookingId),
                OutboxOperations.CancelBooking(BookingId)),
            (
                OutboxOperationKind.ReviewCreate,
                OutboxOperations.CreateReview(BookingId, 5, "Отлично"),
                OutboxOperations.CreateReview(BookingId, 4, "Другое")),
            (
                OutboxOperationKind.SupportRequestCreate,
                OutboxOperations.CreateSupportRequest(
                    BarberSearch.Domain.SupportRequests.SupportTopic.Booking,
                    "Вопрос"),
                OutboxOperations.CreateSupportRequest(
                    BarberSearch.Domain.SupportRequests.SupportTopic.Account,
                    "Другой")),
        };

        foreach (var (_, firstRequest, secondRequest) in requests)
        {
            var harness = new Harness();

            var first = await harness.Service.EnqueueAsync(firstRequest);
            var second = await harness.Service.EnqueueAsync(secondRequest);

            Assert.Equal(first.Operation!.Id, second.Operation!.Id);
            Assert.Equal(1, await harness.Store.CountUnsentAsync(OwnerId));
        }
    }

    [Fact]
    public async Task RetryAsync_FailedOperation_ClearsErrorAndKeepsKeyAndAttempts()
    {
        var harness = new Harness();

        var enqueued = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberId, true));
        var operationId = enqueued.Operation!.Id;

        await harness.Store.ClaimAsync(OwnerId, operationId, Now);
        await harness.Store.MarkAsync(
            OwnerId,
            operationId,
            OutboxOperationStatus.Failed,
            httpStatus: 400,
            errorCode: "user.addFavorite.self",
            ["user.addFavorite.self"],
            nextAttemptAt: null,
            Now);

        harness.Changes.Clear();

        var retried = await harness.Service.RetryAsync(operationId);

        Assert.True(retried);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.Null(operation.LastHttpStatus);
        Assert.Null(operation.LastErrorCode);
        Assert.Empty(operation.LastErrorCodes);
        Assert.Equal(Now, operation.NextAttemptAt);
        Assert.Equal(enqueued.Operation.IdempotencyKey, operation.IdempotencyKey);
        Assert.Equal(1, operation.Attempts);
        Assert.Contains(
            harness.Changes,
            change => change.Kind == OutboxChangeKind.Retrying
                && change.Operation.Id == operationId);
        Assert.Contains(OutboxSyncTrigger.ManualRetry, harness.Sync.Triggers);
    }

    [Fact]
    public async Task RetryAsync_InFlightOperation_ReturnsFalseWithoutChanges()
    {
        var harness = new Harness();

        var enqueued = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberId, true));
        await harness.Store.ClaimAsync(OwnerId, enqueued.Operation!.Id, Now);
        harness.Changes.Clear();

        var retried = await harness.Service.RetryAsync(enqueued.Operation.Id);

        Assert.False(retried);
        Assert.Empty(harness.Changes);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.InFlight, operation.Status);
    }

    [Fact]
    public async Task DeleteAsync_InFlightOperation_ReturnsFalseAndKeepsRow()
    {
        var harness = new Harness();

        var enqueued = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberId, true));
        await harness.Store.ClaimAsync(OwnerId, enqueued.Operation!.Id, Now);

        var deleted = await harness.Service.DeleteAsync(enqueued.Operation.Id);

        Assert.False(deleted);
        Assert.Equal(1, await harness.Store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task DeleteAsync_PendingOperation_RemovesRowAndNotifiesDeleted()
    {
        var harness = new Harness();

        var enqueued = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberId, true));
        harness.Changes.Clear();

        var deleted = await harness.Service.DeleteAsync(enqueued.Operation!.Id);

        Assert.True(deleted);
        Assert.Equal(0, await harness.Store.CountUnsentAsync(OwnerId));

        var change = Assert.Single(harness.Changes);

        Assert.Equal(OutboxChangeKind.Deleted, change.Kind);
        Assert.Equal(enqueued.Operation.Id, change.Operation.Id);
    }

    [Fact]
    public async Task GetOperationsAsync_CurrentOwner_FiltersByOwnerKindAndEntity()
    {
        var harness = new Harness();

        await harness.Service.EnqueueAsync(OutboxOperations.SetFavorite(BarberId, true));
        await harness.Service.EnqueueAsync(OutboxOperations.SetFavorite(OtherBarberId, true));
        await harness.Service.EnqueueAsync(OutboxOperations.UpdateReview(ReviewId, 4, "текст"));

        Assert.Equal(3, (await harness.Service.GetOperationsAsync()).Count);

        var favorite = Assert.Single(await harness.Service.GetOperationsAsync(
            OutboxOperationKind.FavoriteSet,
            OutboxEntityKeys.Barber(BarberId)));

        Assert.Equal(BarberId, Deserialize<FavoriteSetPayload>(favorite).BarberProfileId);

        harness.Owner.Owner = OtherOwnerId;

        Assert.Empty(await harness.Service.GetOperationsAsync());
        Assert.Equal(0, await harness.Service.CountUnsentAsync());
    }

    [Fact]
    public async Task CountUnsentAsync_AllStatuses_CountsCurrentOwnerOnly()
    {
        var harness = new Harness();

        var first = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(BarberId, true));
        var second = await harness.Service.EnqueueAsync(
            OutboxOperations.SetFavorite(OtherBarberId, true));
        await harness.Service.EnqueueAsync(OutboxOperations.UpdateReview(ReviewId, 4, "текст"));

        await harness.Store.ClaimAsync(OwnerId, first.Operation!.Id, Now);
        await harness.Store.MarkAsync(
            OwnerId,
            second.Operation!.Id,
            OutboxOperationStatus.Failed,
            httpStatus: 400,
            errorCode: null,
            [],
            nextAttemptAt: null,
            Now);

        Assert.Equal(3, await harness.Service.CountUnsentAsync());

        harness.Owner.Owner = OtherOwnerId;

        Assert.Equal(0, await harness.Service.CountUnsentAsync());
    }

    [Fact]
    public async Task ClearCurrentOwnerAsync_OwnerRows_DeletesOnlyOwnerAndNotifiesDeleted()
    {
        var harness = new Harness();

        await harness.Service.EnqueueAsync(OutboxOperations.SetFavorite(BarberId, true));
        await harness.Service.EnqueueAsync(OutboxOperations.UpdateReview(ReviewId, 4, "текст"));

        harness.Owner.Owner = OtherOwnerId;
        await harness.Service.EnqueueAsync(OutboxOperations.SetFavorite(OtherBarberId, true));

        harness.Owner.Owner = OwnerId;
        harness.Changes.Clear();

        var removed = await harness.Service.ClearCurrentOwnerAsync();

        Assert.Equal(2, removed);
        Assert.Equal(0, await harness.Store.CountUnsentAsync(OwnerId));
        Assert.Equal(1, await harness.Store.CountUnsentAsync(OtherOwnerId));
        Assert.Equal(
            2,
            harness.Changes.Count(change => change.Kind == OutboxChangeKind.Deleted));
    }

    [Fact]
    public async Task ClearCurrentOwnerAsync_OwnerReceipts_RemovesReceipts()
    {
        var harness = new Harness();
        var bookingId = Guid.Parse("9e900000-0000-4000-8000-0000000000d1");
        var request = OutboxOperations.CreateBooking(
            BarberId,
            Guid.NewGuid(),
            null,
            Guid.NewGuid(),
            new DateOnly(2026, 12, 20),
            Now,
            null,
            2400m) with { IdempotencyKey = "booking-key" };
        var enqueued = (await harness.Service.EnqueueAsync(request)).Operation!;
        await harness.Store.ClaimAsync(OwnerId, enqueued.Id, Now);
        await harness.Store.CompleteWithReceiptAsync(
            OwnerId,
            enqueued.Id,
            OutboxOperationKind.CreateBooking,
            enqueued.EntityKey,
            bookingId,
            Now);

        Assert.Single(await harness.Store.GetReceiptsAsync(OwnerId));

        await harness.Service.ClearCurrentOwnerAsync();

        Assert.Empty(await harness.Store.GetReceiptsAsync(OwnerId));
    }

    [Fact]
    public async Task ReadsAndMutations_UnavailableStore_ReturnEmptyAndZero()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "klipp-outbox-reads-" + Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(directory);
            var blocker = Path.Combine(directory, "blocker");
            await File.WriteAllTextAsync(blocker, "not a directory");

            var service = new OutboxService(
                new SqliteOutboxStore(
                    new SqliteConnectionFactory(blocker, TestKey, new FixedTimeProvider(Now)),
                    new FixedTimeProvider(Now)),
                new FixedOwnerProvider(OwnerId),
                new OutboxEvents(),
                new FakeSync(),
                new FixedTimeProvider(Now));

            Assert.Empty(await service.GetOperationsAsync());
            Assert.Empty(await service.GetOperationsAsync(OutboxOperationKind.FavoriteSet));
            Assert.Equal(0, await service.CountUnsentAsync());
            Assert.False(await service.RetryAsync(Guid.NewGuid()));
            Assert.False(await service.DeleteAsync(Guid.NewGuid()));
            Assert.Equal(0, await service.ClearCurrentOwnerAsync());
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task CountUnsentAsync_WithConflict_CountsConflict()
    {
        var harness = new Harness();
        await ConflictAsync(harness);

        Assert.Equal(1, await harness.Service.CountUnsentAsync());
    }

    [Fact]
    public async Task RetryAsync_Conflict_ReturnsFalseWithoutEventsOrSync()
    {
        var harness = new Harness();
        await ConflictAsync(harness);
        harness.Changes.Clear();
        harness.Sync.Triggers.Clear();

        Assert.False(await harness.Service.RetryAsync(
            Assert.Single(await harness.Store.GetOperationsAsync(OwnerId)).Id));
        Assert.Empty(harness.Changes);
        Assert.Empty(harness.Sync.Triggers);
        Assert.Equal(
            OutboxOperationStatus.Conflict,
            Assert.Single(await harness.Store.GetOperationsAsync(OwnerId)).Status);
    }

    [Fact]
    public async Task DeleteAsync_Conflict_RemovesRowAndNotifiesDeleted()
    {
        var harness = new Harness();
        var conflict = await ConflictAsync(harness);
        harness.Changes.Clear();

        Assert.True(await harness.Service.DeleteAsync(conflict.Id));
        Assert.Equal(0, await harness.Service.CountUnsentAsync());

        var change = Assert.Single(harness.Changes);

        Assert.Equal(OutboxChangeKind.Deleted, change.Kind);
        Assert.Equal(conflict.Id, change.Operation.Id);
    }

    [Fact]
    public async Task EnqueueAsync_WhenConflictExists_ReturnsExistingRow()
    {
        var harness = new Harness();
        var conflict = await ConflictAsync(harness);

        var again = await harness.Service.EnqueueAsync(
            OutboxOperations.UpdateReview(ReviewId, 5, "новое"));

        Assert.Equal(OutboxOperationOutcome.Enqueued, again.Outcome);
        Assert.Equal(conflict.Id, again.Operation!.Id);
        Assert.Equal(OutboxOperationStatus.Conflict, again.Operation.Status);
        Assert.Equal(1, await harness.Service.CountUnsentAsync());
    }

    private static async Task<OutboxOperation> ConflictAsync(Harness harness)
    {
        var enqueued = await harness.Service.EnqueueAsync(
            OutboxOperations.UpdateReview(ReviewId, 4, "правка"));
        var operationId = enqueued.Operation!.Id;

        await harness.Store.ClaimAsync(OwnerId, operationId, Now);

        var marked = await harness.Store.MarkConflictAsync(
            OwnerId,
            operationId,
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
            Now);

        Assert.NotNull(marked);

        return marked!;
    }

    private static T Deserialize<T>(OutboxOperation operation)
        where T : class
    {
        var value = JsonSerializer.Deserialize<T>(operation.PayloadJson, ApiJson.Options);

        Assert.NotNull(value);

        return value;
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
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

    private sealed class Harness
    {
        public Harness()
            : this(OwnerId)
        {
        }

        public Harness(Guid? owner)
        {
            Owner = new FixedOwnerProvider(owner);
            Store = new InMemoryOutboxStore();
            Service = new OutboxService(
                Store,
                Owner,
                Events,
                Sync,
                Clock);

            Events.Changed += (_, args) => Changes.Add(args);
        }

        public FixedOwnerProvider Owner { get; }

        public InMemoryOutboxStore Store { get; }

        public OutboxEvents Events { get; } = new();

        public List<OutboxChangedEventArgs> Changes { get; } = [];

        public FakeSync Sync { get; } = new();

        public FixedTimeProvider Clock { get; } = new(Now);

        public OutboxService Service { get; }
    }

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
        private readonly DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
