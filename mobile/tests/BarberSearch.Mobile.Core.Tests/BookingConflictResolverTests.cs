using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Разрешение конфликтов брони: правка времени/цены и повтор с серверной версией.
/// </summary>
public sealed class BookingConflictResolverTests
{
    private static readonly Guid OwnerId = Guid.Parse("9f400000-0000-4000-8000-000000000001");
    private static readonly Guid BarberId = Guid.Parse("9f400000-0000-4000-8000-0000000000b1");
    private static readonly Guid ServiceId = Guid.Parse("9f400000-0000-4000-8000-0000000000b2");
    private static readonly Guid SalonId = Guid.Parse("9f400000-0000-4000-8000-0000000000c1");
    private static readonly Guid BookingId = Guid.Parse("9f400000-0000-4000-8000-0000000000d1");
    private static readonly DateOnly SlotDate = new(2026, 12, 20);
    private static readonly DateTimeOffset SlotStart = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CreateBooking_RetryMine_ReturnsFalse_EditAndRetryChangesPayloadKeepsKey()
    {
        var harness = new ResolverHarness();
        var request = OutboxOperations.CreateBooking(
            BarberId,
            ServiceId,
            null,
            SalonId,
            SlotDate,
            SlotStart,
            null,
            2400m) with { IdempotencyKey = "key-1" };
        var operation = await harness.ConflictAsync(
            request,
            new OutboxConflict(
                "booking.create.priceChanged",
                "bookings",
                CreatePayload(request).RequestId,
                null,
                false,
                null));

        Assert.False(await harness.Resolver.RetryMineAsync(operation.Id));
        Assert.Equal(
            OutboxOperationStatus.Conflict,
            (await harness.Store.GetOperationAsync(OwnerId, operation.Id))!.Status);

        var updated = CreatePayload(request) with
        {
            StartAt = SlotStart.AddHours(1),
            ExpectedPrice = 2600m,
        };
        var changed = await harness.Resolver.EditAndRetryAsync(
            operation.Id,
            JsonSerializer.Serialize(updated, ApiJson.Options));

        Assert.True(changed);
        var stored = await harness.Store.GetOperationAsync(OwnerId, operation.Id);

        Assert.NotNull(stored);
        Assert.Equal(OutboxOperationStatus.Pending, stored!.Status);
        Assert.Equal(operation.Id, stored.Id);
        Assert.Equal("key-1", stored.IdempotencyKey);
        Assert.Equal(operation.Kind, stored.Kind);
        Assert.Equal(operation.EntityKey, stored.EntityKey);

        var payload = CreatePayloadFromJson(stored.PayloadJson);

        Assert.Equal(SlotStart.AddHours(1), payload.StartAt);
        Assert.Equal(2600m, payload.ExpectedPrice);
        Assert.Equal(OutboxChangeKind.Retrying, Assert.Single(harness.Changes).Kind);
        Assert.Contains(OutboxSyncTrigger.ManualRetry, harness.Sync.Triggers);
    }

    [Fact]
    public async Task CreateBooking_WrongRequestId_IsRejectedAndStaysConflict()
    {
        var harness = new ResolverHarness();
        var request = OutboxOperations.CreateBooking(
            BarberId, ServiceId, null, SalonId, SlotDate, SlotStart, null, 2400m)
            with { IdempotencyKey = "key-1" };
        var operation = await harness.ConflictAsync(
            request,
            new OutboxConflict(
                "booking.create.priceChanged",
                "bookings",
                CreatePayload(request).RequestId,
                null,
                false,
                null));
        var changed = await harness.Resolver.EditAndRetryAsync(
            operation.Id,
            OutboxOperations.CreateBooking(
                BarberId, ServiceId, null, SalonId, SlotDate, SlotStart.AddHours(1), null, 2600m)
                .PayloadJson);

        Assert.False(changed);
        Assert.Equal(
            OutboxOperationStatus.Conflict,
            (await harness.Store.GetOperationAsync(OwnerId, operation.Id))!.Status);
        Assert.Equal("key-1", (await harness.Store.GetOperationAsync(OwnerId, operation.Id))!.IdempotencyKey);
    }

    [Fact]
    public async Task RescheduleBooking_RetryMine_UpdatesExpectedVersionAndKeepsKey()
    {
        var harness = new ResolverHarness();
        var request = OutboxOperations.RescheduleBooking(
            BookingId,
            SlotDate,
            SlotStart,
            Now.AddHours(-1)) with { IdempotencyKey = "key-1" };
        var serverVersion = Now.AddMinutes(30);
        var operation = await harness.ConflictAsync(
            request,
            new OutboxConflict(
                "booking.update.concurrencyConflict",
                "bookings",
                BookingId,
                serverVersion,
                false,
                "{}"));

        Assert.True(await harness.Resolver.RetryMineAsync(operation.Id));

        var stored = await harness.Store.GetOperationAsync(OwnerId, operation.Id);

        Assert.NotNull(stored);
        Assert.Equal(OutboxOperationStatus.Pending, stored!.Status);
        Assert.Equal("key-1", stored.IdempotencyKey);
        Assert.Equal(operation.Kind, stored.Kind);
        Assert.Equal(operation.EntityKey, stored.EntityKey);

        var payload = ReschedulePayload(stored.PayloadJson);

        Assert.Equal(serverVersion, payload.ExpectedUpdatedAt);
        Assert.Equal(SlotStart, payload.StartAt);
        Assert.Equal(BookingId, payload.BookingId);
    }

    [Fact]
    public async Task RescheduleBooking_EditAndRetry_ChangesSlotAndUsesServerVersion()
    {
        var harness = new ResolverHarness();
        var request = OutboxOperations.RescheduleBooking(
            BookingId,
            SlotDate,
            SlotStart,
            Now.AddHours(-1)) with { IdempotencyKey = "key-1" };
        var serverVersion = Now.AddMinutes(30);
        var operation = await harness.ConflictAsync(
            request,
            new OutboxConflict(
                "booking.reschedule.overlap",
                "bookings",
                BookingId,
                serverVersion,
                false,
                "{}"));
        var newStart = SlotStart.AddHours(2);
        var changed = await harness.Resolver.EditAndRetryAsync(
            operation.Id,
            JsonSerializer.Serialize(
                new RescheduleBookingPayload(BookingId, SlotDate, newStart, null),
                ApiJson.Options));

        Assert.True(changed);
        var stored = await harness.Store.GetOperationAsync(OwnerId, operation.Id);

        Assert.NotNull(stored);
        Assert.Equal(OutboxOperationStatus.Pending, stored!.Status);
        Assert.Equal("key-1", stored.IdempotencyKey);

        var payload = ReschedulePayload(stored.PayloadJson);

        Assert.Equal(newStart, payload.StartAt);
        Assert.Equal(serverVersion, payload.ExpectedUpdatedAt);
    }

    [Fact]
    public async Task RescheduleBooking_RetryMineWithoutVersion_ReturnsFalse()
    {
        var harness = new ResolverHarness();
        var request = OutboxOperations.RescheduleBooking(
            BookingId,
            SlotDate,
            SlotStart,
            null) with { IdempotencyKey = "key-1" };
        var operation = await harness.ConflictAsync(
            request,
            new OutboxConflict(
                "booking.reschedule.overlap",
                "bookings",
                BookingId,
                null,
                false,
                null));

        Assert.False(await harness.Resolver.RetryMineAsync(operation.Id));
        Assert.Equal(
            OutboxOperationStatus.Conflict,
            (await harness.Store.GetOperationAsync(OwnerId, operation.Id))!.Status);
    }

    [Fact]
    public async Task RescheduleBooking_WrongBookingId_IsRejected()
    {
        var harness = new ResolverHarness();
        var request = OutboxOperations.RescheduleBooking(
            BookingId,
            SlotDate,
            SlotStart,
            null) with { IdempotencyKey = "key-1" };
        var operation = await harness.ConflictAsync(
            request,
            new OutboxConflict(
                "booking.reschedule.overlap",
                "bookings",
                BookingId,
                Now,
                false,
                "{}"));

        Assert.False(await harness.Resolver.EditAndRetryAsync(
            operation.Id,
            JsonSerializer.Serialize(
                new RescheduleBookingPayload(Guid.NewGuid(), SlotDate, SlotStart, null),
                ApiJson.Options)));
        Assert.Equal(
            OutboxOperationStatus.Conflict,
            (await harness.Store.GetOperationAsync(OwnerId, operation.Id))!.Status);
    }

    private static CreateBookingPayload CreatePayload(OutboxEnqueueRequest request) =>
        JsonSerializer.Deserialize<CreateBookingPayload>(request.PayloadJson, ApiJson.Options)
        ?? throw new InvalidOperationException("Payload не разобран.");

    private static CreateBookingPayload CreatePayloadFromJson(string payloadJson) =>
        JsonSerializer.Deserialize<CreateBookingPayload>(payloadJson, ApiJson.Options)
        ?? throw new InvalidOperationException("Payload не разобран.");

    private static RescheduleBookingPayload ReschedulePayload(string payloadJson) =>
        JsonSerializer.Deserialize<RescheduleBookingPayload>(payloadJson, ApiJson.Options)
        ?? throw new InvalidOperationException("Payload не разобран.");

    private sealed class ResolverHarness
    {
        public ResolverHarness()
        {
            Resolver = new OutboxConflictResolver(Store, Owner, Events, Sync, Clock);
        }

        public InMemoryOutboxStore Store { get; } = new();

        public FixedOwnerProvider Owner { get; } = new(OwnerId);

        public OutboxEvents Events { get; } = new();

        public NoopSync Sync { get; } = new();

        public FixedTimeProvider Clock { get; } = new(Now);

        public List<OutboxChangedEventArgs> Changes { get; } = [];

        public OutboxConflictResolver Resolver { get; }

        public async Task<OutboxOperation> ConflictAsync(
            OutboxEnqueueRequest request,
            OutboxConflict conflict)
        {
            Events.Changed += (_, args) => Changes.Add(args);
            var operation = await Store.EnqueueAsync(OwnerId, request, Now);
            await Store.ClaimAsync(OwnerId, operation.Id, Now);
            await Store.MarkConflictAsync(
                OwnerId,
                operation.Id,
                conflict,
                httpStatus: 409,
                errorCode: conflict.Code,
                [conflict.Code],
                Now);

            return operation;
        }
    }

    private sealed class NoopSync : IOutboxSync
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

    private sealed class FixedOwnerProvider(Guid owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<Guid?>(owner);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
