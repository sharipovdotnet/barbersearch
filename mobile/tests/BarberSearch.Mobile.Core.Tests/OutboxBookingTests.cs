using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Новые виды outbox брони: payload, ключи сущностей, дедупликация, квитанции и очистка владельца.
/// </summary>
/// <remarks>
/// Хранилище в памяти повторяет правила SQLite-хранилища; атомарность транзакций SQLite
/// проверяется отдельно в <see cref="SqliteOutboxStoreV3Tests"/>.
/// </remarks>
public sealed class OutboxBookingTests
{
    private static readonly Guid OwnerId = Guid.Parse("9ed00000-0000-4000-8000-000000000001");
    private static readonly Guid OtherOwnerId = Guid.Parse("9ed00000-0000-4000-8000-000000000002");
    private static readonly Guid BarberId = Guid.Parse("9ed00000-0000-4000-8000-0000000000b1");
    private static readonly Guid ServiceId = Guid.Parse("9ed00000-0000-4000-8000-0000000000b2");
    private static readonly Guid HairServiceId = Guid.Parse("9ed00000-0000-4000-8000-0000000000b3");
    private static readonly Guid SalonId = Guid.Parse("9ed00000-0000-4000-8000-0000000000c1");
    private static readonly Guid BookingId = Guid.Parse("9ed00000-0000-4000-8000-0000000000d1");
    private static readonly Guid CreatedBookingId = Guid.Parse("9ed00000-0000-4000-8000-0000000000d2");
    private static readonly DateOnly SlotDate = new(2026, 12, 20);
    private static readonly DateTimeOffset SlotStart = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly LocalDatabaseKey TestKey = new(
        "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=",
        Convert.FromBase64String("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8="));

    [Fact]
    public void OutboxOperationKind_NewKinds_AppendWithoutChangingExistingValues()
    {
        Assert.Equal(8, (int)OutboxOperationKind.ProfileUpdate);
        Assert.Equal(9, (int)OutboxOperationKind.CreateBooking);
        Assert.Equal(10, (int)OutboxOperationKind.RescheduleBooking);
    }

    [Fact]
    public void OutboxOperations_CreateBooking_GeneratesRequestEntityKeyAndClientSnapshot()
    {
        var request = OutboxOperations.CreateBooking(
            BarberId,
            ServiceId,
            HairServiceId,
            SalonId,
            SlotDate,
            SlotStart,
            "короче сзади",
            2400m,
            "Мастер",
            "Стрижка",
            "Салон",
            "Europe/Moscow");

        Assert.Equal(OutboxOperationKind.CreateBooking, request.Kind);

        var payload = Assert.IsType<CreateBookingPayload>(
            JsonSerializer.Deserialize<CreateBookingPayload>(request.PayloadJson, ApiJson.Options));

        Assert.NotEqual(Guid.Empty, payload.RequestId);
        Assert.Equal($"booking-draft:{payload.RequestId:N}", request.EntityKey);
        Assert.Equal(BarberId, payload.BarberProfileId);
        Assert.Equal(ServiceId, payload.BarberServiceId);
        Assert.Equal(HairServiceId, payload.HairServiceId);
        Assert.Equal(SalonId, payload.SalonId);
        Assert.Equal(SlotDate, payload.SlotDate);
        Assert.Equal(SlotStart, payload.StartAt);
        Assert.Equal("короче сзади", payload.CustomerNote);
        Assert.Equal(2400m, payload.ExpectedPrice);
        Assert.Equal("Мастер", payload.BarberName);
        Assert.Equal("Стрижка", payload.ServiceName);
        Assert.Equal("Салон", payload.SalonName);
        Assert.Equal("Europe/Moscow", payload.SalonTimeZoneId);
    }

    [Fact]
    public void OutboxOperations_CreateBookingTwice_ProducesDistinctDrafts()
    {
        var first = OutboxOperations.CreateBooking(
            BarberId, ServiceId, null, SalonId, SlotDate, SlotStart, null, 1000m);
        var second = OutboxOperations.CreateBooking(
            BarberId, ServiceId, null, SalonId, SlotDate, SlotStart, null, 1000m);

        Assert.NotEqual(first.EntityKey, second.EntityKey);
    }

    [Fact]
    public void OutboxOperations_RescheduleBooking_UsesBookingEntityKeyAndExpectedVersion()
    {
        var expectedUpdatedAt = Now.AddHours(-1);
        var request = OutboxOperations.RescheduleBooking(
            BookingId,
            SlotDate,
            SlotStart,
            expectedUpdatedAt);

        Assert.Equal(OutboxOperationKind.RescheduleBooking, request.Kind);
        Assert.Equal(OutboxEntityKeys.Booking(BookingId), request.EntityKey);

        var payload = Assert.IsType<RescheduleBookingPayload>(
            JsonSerializer.Deserialize<RescheduleBookingPayload>(request.PayloadJson, ApiJson.Options));

        Assert.Equal(BookingId, payload.BookingId);
        Assert.Equal(SlotDate, payload.SlotDate);
        Assert.Equal(SlotStart, payload.StartAt);
        Assert.Equal(expectedUpdatedAt, payload.ExpectedUpdatedAt);
    }

    [Fact]
    public async Task OutboxService_SameExplicitKey_ReturnsExistingOperation()
    {
        var harness = new BookingHarness();
        var request = OutboxOperations.RescheduleBooking(BookingId, SlotDate, SlotStart, null)
            with { IdempotencyKey = "same-key" };

        var first = await harness.Service.EnqueueAsync(request);
        var second = await harness.Service.EnqueueAsync(request);

        Assert.Equal(OutboxOperationOutcome.Enqueued, first.Outcome);
        Assert.NotNull(first.Operation);
        Assert.Equal(first.Operation!.Id, second.Operation!.Id);
        Assert.Equal("same-key", second.Operation.IdempotencyKey);
        Assert.Equal(1, await harness.Store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task CompleteWithReceipt_ThenReceipts_UnseenSeenAndClear()
    {
        var store = new InMemoryOutboxStore();
        var enqueued = await store.EnqueueAsync(
            OwnerId,
            OutboxOperations.CreateBooking(
                BarberId, ServiceId, null, SalonId, SlotDate, SlotStart, null, 2400m)
                with { IdempotencyKey = "key-1" },
            Now);
        await store.ClaimAsync(OwnerId, enqueued.Id, Now);
        var completedAt = Now.AddMinutes(1);

        var completed = await store.CompleteWithReceiptAsync(
            OwnerId,
            enqueued.Id,
            OutboxOperationKind.CreateBooking,
            enqueued.EntityKey,
            CreatedBookingId,
            completedAt);

        Assert.NotNull(completed);
        Assert.Empty(await store.GetOperationsAsync(OwnerId));

        var receipts = new OutboxReceipts(
            store,
            new FixedOwnerProvider(OwnerId),
            new FixedTimeProvider(Now.AddMinutes(5)));
        var unseen = Assert.Single(await receipts.GetUnseenAsync());

        Assert.Equal(enqueued.Id, unseen.OperationId);
        Assert.Equal(OutboxOperationKind.CreateBooking, unseen.Kind);
        Assert.Equal(enqueued.EntityKey, unseen.EntityKey);
        Assert.Equal(CreatedBookingId, unseen.BookingId);
        Assert.Equal(completedAt, unseen.CompletedAt);
        Assert.Null(unseen.SeenAt);

        Assert.True(await receipts.MarkSeenAsync(enqueued.Id));
        Assert.Empty(await receipts.GetUnseenAsync());
        Assert.False(await receipts.MarkSeenAsync(enqueued.Id));
        Assert.Equal(1, await receipts.ClearCurrentOwnerAsync());
        Assert.Empty(await store.GetReceiptsAsync(OwnerId));
    }

    [Fact]
    public async Task OutboxService_ClearCurrentOwner_RemovesReceiptsOfOwnerOnly()
    {
        var harness = new BookingHarness();
        var request = OutboxOperations.CreateBooking(
            BarberId, ServiceId, null, SalonId, SlotDate, SlotStart, null, 2400m)
            with { IdempotencyKey = "key-1" };
        var enqueued = (await harness.Service.EnqueueAsync(request)).Operation!;
        await harness.Store.ClaimAsync(OwnerId, enqueued.Id, Now);
        await harness.Store.CompleteWithReceiptAsync(
            OwnerId,
            enqueued.Id,
            OutboxOperationKind.CreateBooking,
            enqueued.EntityKey,
            CreatedBookingId,
            Now);

        var other = await harness.Store.EnqueueAsync(
            OtherOwnerId,
            OutboxOperations.CreateBooking(
                BarberId, ServiceId, null, SalonId, SlotDate, SlotStart, null, 2400m)
                with { IdempotencyKey = "other-key" },
            Now);
        await harness.Store.ClaimAsync(OtherOwnerId, other.Id, Now);
        await harness.Store.CompleteWithReceiptAsync(
            OtherOwnerId,
            other.Id,
            OutboxOperationKind.CreateBooking,
            other.EntityKey,
            CreatedBookingId,
            Now);

        Assert.Equal(0, await harness.Service.ClearCurrentOwnerAsync());
        Assert.Empty(await harness.Store.GetReceiptsAsync(OwnerId));
        Assert.Single(await harness.Store.GetReceiptsAsync(OtherOwnerId));
    }

    [Fact]
    public async Task OutboxReceipts_WithoutOwner_ReturnsEmptyFalseZero()
    {
        var store = new InMemoryOutboxStore();
        var receipts = new OutboxReceipts(
            store,
            new FixedOwnerProvider(null),
            new FixedTimeProvider(Now));

        Assert.Empty(await receipts.GetUnseenAsync());
        Assert.False(await receipts.MarkSeenAsync(Guid.NewGuid()));
        Assert.Equal(0, await receipts.ClearCurrentOwnerAsync());
    }

    [Fact]
    public async Task OutboxReceipts_UnavailableStore_ReturnsEmptyFalseZero()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "klipp-outbox-receipts-" + Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(directory);
            var blocker = Path.Combine(directory, "blocker");
            await File.WriteAllTextAsync(blocker, "not a directory");
            var clock = new FixedTimeProvider(Now);
            var store = new SqliteOutboxStore(
                new SqliteConnectionFactory(blocker, TestKey, clock),
                clock);
            var receipts = new OutboxReceipts(store, new FixedOwnerProvider(OwnerId), clock);

            Assert.Empty(await receipts.GetUnseenAsync());
            Assert.False(await receipts.MarkSeenAsync(Guid.NewGuid()));
            Assert.Equal(0, await receipts.ClearCurrentOwnerAsync());
        }
        finally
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
    }

    private sealed class BookingHarness
    {
        public BookingHarness()
        {
            Owner = new FixedOwnerProvider(OwnerId);
            Store = new InMemoryOutboxStore();
            Service = new OutboxService(
                Store,
                Owner,
                Events,
                new NoopSync(),
                new FixedTimeProvider(Now));
        }

        public InMemoryOutboxStore Store { get; } = new();

        public FixedOwnerProvider Owner { get; }

        public OutboxEvents Events { get; } = new();

        public OutboxService Service { get; }
    }

    private sealed class NoopSync : IOutboxSync
    {
        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));

        public void RequestSync(OutboxSyncTrigger trigger)
        {
        }
    }

    private sealed class FixedOwnerProvider(Guid? owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(owner);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
