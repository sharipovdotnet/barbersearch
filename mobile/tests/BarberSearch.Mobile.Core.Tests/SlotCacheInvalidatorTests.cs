using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Инвалидатор кэша слотов по событиям очереди.
/// </summary>
public sealed class SlotCacheInvalidatorTests
{
    private static readonly Guid OwnerId = Guid.Parse("9f200000-0000-4000-8000-000000000001");
    private static readonly Guid BarberId = Guid.Parse("9f200000-0000-4000-8000-0000000000b1");
    private static readonly Guid ServiceId = Guid.Parse("9f200000-0000-4000-8000-0000000000b2");
    private static readonly Guid HairServiceId = Guid.Parse("9f200000-0000-4000-8000-0000000000b3");
    private static readonly Guid SalonId = Guid.Parse("9f200000-0000-4000-8000-0000000000c1");
    private static readonly Guid BookingId = Guid.Parse("9f200000-0000-4000-8000-0000000000d1");
    private static readonly DateOnly SlotDate = new(2026, 12, 20);
    private static readonly DateTimeOffset SlotStart = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(OutboxChangeKind.Enqueued)]
    [InlineData(OutboxChangeKind.Completed)]
    [InlineData(OutboxChangeKind.Conflict)]
    [InlineData(OutboxChangeKind.Failed)]
    [InlineData(OutboxChangeKind.Deleted)]
    public async Task Event_CreateBookingChange_RemovesBarberDayKey(OutboxChangeKind kind)
    {
        var harness = new InvalidationHarness();
        var request = CreateRequest();
        var key = CacheKeys.Public(
            CacheKeys.BarberSlots(BarberId, SalonId, HairServiceId, SlotDate));
        await harness.Storage.WriteAsync(key, "cached");

        harness.Events.Notify(kind, Operation(request, OutboxOperationStatus.Pending));

        Assert.Null(await harness.Storage.ReadAsync<string>(key));
    }

    [Theory]
    [InlineData(OutboxChangeKind.Enqueued)]
    [InlineData(OutboxChangeKind.Completed)]
    [InlineData(OutboxChangeKind.Conflict)]
    [InlineData(OutboxChangeKind.Failed)]
    [InlineData(OutboxChangeKind.Deleted)]
    public async Task Event_RescheduleBookingChange_RemovesRescheduleKey(OutboxChangeKind kind)
    {
        var harness = new InvalidationHarness();
        var request = OutboxOperations.RescheduleBooking(BookingId, SlotDate, SlotStart, null);
        var key = CacheKeys.User(CacheKeys.RescheduleSlots(BookingId, SlotDate));
        await harness.Storage.WriteAsync(key, "cached");

        harness.Events.Notify(kind, Operation(request, OutboxOperationStatus.Pending));

        Assert.Null(await harness.Storage.ReadAsync<string>(key));
    }

    [Fact]
    public async Task Event_Retrying_DoesNotRemoveCache()
    {
        var harness = new InvalidationHarness();
        var request = CreateRequest();
        var key = CacheKeys.Public(
            CacheKeys.BarberSlots(BarberId, SalonId, HairServiceId, SlotDate));
        await harness.Storage.WriteAsync(key, "cached");

        harness.Events.Notify(
            OutboxChangeKind.Retrying,
            Operation(request, OutboxOperationStatus.Pending));

        Assert.NotNull(await harness.Storage.ReadAsync<string>(key));
    }

    [Fact]
    public async Task Event_OtherOperationKind_DoesNotTouchCache()
    {
        var harness = new InvalidationHarness();
        var request = OutboxOperations.SetFavorite(BarberId, true);
        var key = CacheKeys.Public(
            CacheKeys.BarberSlots(BarberId, SalonId, HairServiceId, SlotDate));
        await harness.Storage.WriteAsync(key, "cached");

        harness.Events.Notify(
            OutboxChangeKind.Enqueued,
            Operation(request, OutboxOperationStatus.Pending));

        Assert.NotNull(await harness.Storage.ReadAsync<string>(key));
    }

    [Fact]
    public async Task Event_OldPayloadWithoutSlotDate_IsIgnoredWithoutThrow()
    {
        var harness = new InvalidationHarness();
        var key = CacheKeys.Public(
            CacheKeys.BarberSlots(BarberId, SalonId, HairServiceId, SlotDate));
        await harness.Storage.WriteAsync(key, "cached");
        var operation = new OutboxOperation(
            Guid.NewGuid(),
            OwnerId,
            OutboxOperationKind.CreateBooking,
            "booking-draft:old",
            $$"""
            {
              "requestId": "{{Guid.NewGuid():D}}",
              "barberProfileId": "{{BarberId:D}}",
              "barberServiceId": "{{ServiceId:D}}",
              "salonId": "{{SalonId:D}}",
              "startAt": "2026-12-20T10:00:00+00:00"
            }
            """,
            "key",
            OutboxOperationStatus.Pending,
            0,
            Now,
            Now,
            null,
            null,
            null,
            []);

        harness.Events.Notify(OutboxChangeKind.Enqueued, operation);

        Assert.NotNull(await harness.Storage.ReadAsync<string>(key));
    }

    [Fact]
    public async Task Event_BrokenPayload_IsSwallowed()
    {
        var harness = new InvalidationHarness();
        var operation = new OutboxOperation(
            Guid.NewGuid(),
            OwnerId,
            OutboxOperationKind.CreateBooking,
            "booking-draft:broken",
            "not-json",
            "key",
            OutboxOperationStatus.Pending,
            0,
            Now,
            Now,
            null,
            null,
            null,
            []);

        harness.Events.Notify(OutboxChangeKind.Enqueued, operation);

        Assert.NotNull(harness.Invalidator);
    }

    private static OutboxEnqueueRequest CreateRequest() =>
        OutboxOperations.CreateBooking(
            BarberId,
            ServiceId,
            HairServiceId,
            SalonId,
            SlotDate,
            SlotStart,
            null,
            2400m);

    private static OutboxOperation Operation(
        OutboxEnqueueRequest request,
        OutboxOperationStatus status) =>
        new(
            Guid.NewGuid(),
            OwnerId,
            request.Kind,
            request.EntityKey,
            request.PayloadJson,
            "key",
            status,
            0,
            Now,
            Now,
            null,
            null,
            null,
            []);

    private sealed class InvalidationHarness
    {
        public InvalidationHarness()
        {
            Invalidator = new BookingSlotCacheInvalidator(Events, Storage);
        }

        public InMemoryLocalCache Storage { get; } = new(new FixedTimeProvider(Now));

        public OutboxEvents Events { get; } = new();

        public BookingSlotCacheInvalidator Invalidator { get; }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
