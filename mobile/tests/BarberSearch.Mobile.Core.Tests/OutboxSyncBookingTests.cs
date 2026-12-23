using System.Net;
using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Отправка новых видов outbox: успех с квитанцией, классификация ошибок и повторы.
/// </summary>
public sealed class OutboxSyncBookingTests
{
    private static readonly Guid OwnerId = Guid.Parse("9ef00000-0000-4000-8000-000000000001");
    private static readonly Guid BarberId = Guid.Parse("9ef00000-0000-4000-8000-0000000000b1");
    private static readonly Guid ServiceId = Guid.Parse("9ef00000-0000-4000-8000-0000000000b2");
    private static readonly Guid HairServiceId = Guid.Parse("9ef00000-0000-4000-8000-0000000000b3");
    private static readonly Guid SalonId = Guid.Parse("9ef00000-0000-4000-8000-0000000000c1");
    private static readonly Guid BookingId = Guid.Parse("9ef00000-0000-4000-8000-0000000000d1");
    private static readonly Guid CreatedBookingId = Guid.Parse("9ef00000-0000-4000-8000-0000000000d2");
    private static readonly DateOnly SlotDate = new(2026, 12, 20);
    private static readonly DateTimeOffset SlotStart = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SyncAsync_CreateBooking_Success_CompletesWithReceiptAndSendsPrice()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Create = (_, _) => Task.FromResult(CreatedBookingId);
        var request = CreateRequest("key-1");
        var enqueued = await harness.Store.EnqueueAsync(OwnerId, request, Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Equal(0, result.PendingCount);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));

        var call = Assert.Single(harness.Bookings.CreateCalls);

        Assert.Equal(BarberId, call.BarberProfileId);
        Assert.Equal(ServiceId, call.BarberServiceId);
        Assert.Equal(SalonId, call.SalonId);
        Assert.Equal(SlotStart, call.StartAt);
        Assert.Equal("key-1", call.IdempotencyKey);
        Assert.Equal("короче сзади", call.CustomerNote);
        Assert.Equal(2400m, call.ExpectedPrice);

        var receipt = Assert.Single(await harness.Store.GetReceiptsAsync(OwnerId));

        Assert.Equal(enqueued.Id, receipt.OperationId);
        Assert.Equal(OutboxOperationKind.CreateBooking, receipt.Kind);
        Assert.Equal(enqueued.EntityKey, receipt.EntityKey);
        Assert.Equal(CreatedBookingId, receipt.BookingId);
        Assert.Null(receipt.SeenAt);
        Assert.Equal(OutboxChangeKind.Completed, Assert.Single(harness.Changes).Kind);
    }

    [Fact]
    public async Task SyncAsync_RescheduleBooking_Success_CompletesWithReceiptAndSendsKeyAndVersion()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Reschedule = (_, _) => Task.CompletedTask;
        var expectedUpdatedAt = Start.AddHours(-1);
        var request = OutboxOperations.RescheduleBooking(
            BookingId,
            SlotDate,
            SlotStart,
            expectedUpdatedAt) with { IdempotencyKey = "key-1" };
        var enqueued = await harness.Store.EnqueueAsync(OwnerId, request, Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Empty(await harness.Store.GetOperationsAsync(OwnerId));

        var call = Assert.Single(harness.Bookings.RescheduleCalls);

        Assert.Equal(BookingId, call.BookingId);
        Assert.Equal(SlotStart, call.StartAt);
        Assert.Equal("key-1", call.IdempotencyKey);
        Assert.Equal(expectedUpdatedAt, call.ExpectedUpdatedAt);

        var receipt = Assert.Single(await harness.Store.GetReceiptsAsync(OwnerId));

        Assert.Equal(enqueued.Id, receipt.OperationId);
        Assert.Equal(OutboxOperationKind.RescheduleBooking, receipt.Kind);
        Assert.Equal(BookingId, receipt.BookingId);
        Assert.Null(receipt.SeenAt);
    }

    [Fact]
    public async Task SyncAsync_CreateBooking_PriceChanged_BecomesConflictAndIsNotRetried()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Create = (_, _) => Task.FromException<Guid>(
            Api(HttpStatusCode.Conflict, "booking.create.priceChanged"));
        var request = CreateRequest("key-1");
        await harness.Store.EnqueueAsync(OwnerId, request, Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.ConflictCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(0, result.CompletedCount);
        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Conflict, operation.Status);
        Assert.NotNull(operation.Conflict);
        Assert.Equal("bookings", operation.Conflict!.Resource);
        Assert.Equal(
            CreatePayload(request).RequestId,
            operation.Conflict.EntityId);
        Assert.Null(operation.Conflict.CurrentUpdatedAt);
        Assert.Null(operation.Conflict.CurrentJson);
        Assert.Empty(await harness.Store.GetReceiptsAsync(OwnerId));
        Assert.Equal(OutboxChangeKind.Conflict, Assert.Single(harness.Changes).Kind);

        var calls = harness.Bookings.CreateCalls.Count;
        var retry = await harness.Sync.SyncAsync(OutboxSyncTrigger.ManualRetry);

        Assert.Equal(calls, harness.Bookings.CreateCalls.Count);
        Assert.Equal(0, retry.CompletedCount);
        Assert.Equal(0, retry.ConflictCount);
    }

    [Fact]
    public async Task SyncAsync_CreateBooking_StartAtInPast_BecomesConflictWithoutCurrent()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Create = (_, _) => Task.FromException<Guid>(
            Api(HttpStatusCode.BadRequest, "booking.create.startAt.inPast"));
        var request = CreateRequest("key-1");
        await harness.Store.EnqueueAsync(OwnerId, request, Start);

        await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Conflict, operation.Status);
        Assert.Equal(CreatePayload(request).RequestId, operation.Conflict!.EntityId);
        Assert.Null(operation.Conflict.CurrentJson);
    }

    [Fact]
    public async Task SyncAsync_CreateBooking_IdempotencyConflict_BecomesFailed()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Create = (_, _) => Task.FromException<Guid>(
            Api(HttpStatusCode.Conflict, "booking.create.idempotencyKeyConflict"));
        await harness.Store.EnqueueAsync(OwnerId, CreateRequest("key-1"), Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.FailedCount);
        Assert.Equal(OutboxOperationStatus.Failed,
            Assert.Single(await harness.Store.GetOperationsAsync(OwnerId)).Status);
        Assert.Empty(await harness.Store.GetReceiptsAsync(OwnerId));
    }

    [Fact]
    public async Task SyncAsync_CreateBooking_NotFound_BecomesFailed()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Create = (_, _) => Task.FromException<Guid>(
            Api(HttpStatusCode.NotFound, "barberProfile.service.notFound"));
        await harness.Store.EnqueueAsync(OwnerId, CreateRequest("key-1"), Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.FailedCount);
        Assert.Equal(OutboxOperationStatus.Failed,
            Assert.Single(await harness.Store.GetOperationsAsync(OwnerId)).Status);
    }

    [Fact]
    public async Task SyncAsync_CreateBooking_TooManyRequests_StaysPendingAndRetries()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var calls = 0;
        harness.Bookings.Create = (_, _) => ++calls == 1
            ? Task.FromException<Guid>(Api(HttpStatusCode.TooManyRequests, "rateLimit.exceeded"))
            : Task.FromResult(CreatedBookingId);
        await harness.Store.EnqueueAsync(OwnerId, CreateRequest("key-1"), Start);

        var first = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(0, first.ConflictCount);
        Assert.Equal(1, first.PendingCount);
        var pending = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Pending, pending.Status);
        Assert.NotNull(pending.NextAttemptAt);
        Assert.Equal("rateLimit.exceeded", pending.LastErrorCode);

        var second = await harness.Sync.SyncAsync(OutboxSyncTrigger.ManualRetry);

        Assert.Equal(1, second.CompletedCount);
        Assert.Single(await harness.Store.GetReceiptsAsync(OwnerId));
    }

    [Fact]
    public async Task SyncAsync_CreateBooking_TransportFailure_StaysPending()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Create = (_, _) => Task.FromException<Guid>(
            new HttpRequestException("offline"));
        await harness.Store.EnqueueAsync(OwnerId, CreateRequest("key-1"), Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.PendingCount);
        var pending = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Pending, pending.Status);
        Assert.Equal("transport", pending.LastErrorCode);
    }

    [Fact]
    public async Task SyncAsync_CreateBooking_Unauthorized_PausesSessionAndKeepsRow()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Create = (_, _) => Task.FromException<Guid>(
            Api(HttpStatusCode.Unauthorized, "auth.unauthorized"));
        await harness.Store.EnqueueAsync(OwnerId, CreateRequest("key-1"), Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.True(result.PausedForSession);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(OutboxOperationStatus.Pending,
            Assert.Single(await harness.Store.GetOperationsAsync(OwnerId)).Status);
    }

    [Fact]
    public async Task SyncAsync_RescheduleBooking_StatusConflictWithCurrent_StoresSnapshot()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var updatedAt = Start.AddMinutes(30);
        var current = JsonSerializer.SerializeToElement(
            new
            {
                resource = "bookings",
                id = BookingId,
                updatedAt,
                data = new
                {
                    id = BookingId,
                    status = "Completed",
                },
            },
            ApiJson.Options);
        harness.Bookings.Reschedule = (_, _) => Task.FromException(
            new BarberSearchApiException(
                HttpStatusCode.Conflict,
                "The booking can no longer be rescheduled.",
                ["booking.reschedule.status"],
                new Dictionary<string, string[]>(),
                current: current));
        await harness.Store.EnqueueAsync(
            OwnerId,
            RescheduleRequest("key-1"),
            Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.ConflictCount);
        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Conflict, operation.Status);
        Assert.NotNull(operation.Conflict);
        Assert.Equal(BookingId, operation.Conflict!.EntityId);
        Assert.Equal("bookings", operation.Conflict.Resource);
        Assert.Equal(updatedAt, operation.Conflict.CurrentUpdatedAt);
        Assert.Contains("\"Completed\"", operation.Conflict.CurrentJson, StringComparison.Ordinal);
        Assert.Empty(await harness.Store.GetReceiptsAsync(OwnerId));
    }

    [Fact]
    public async Task SyncAsync_RescheduleBooking_ConflictWithoutCurrent_BecomesFailed()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Reschedule = (_, _) => Task.FromException(
            Api(HttpStatusCode.Conflict, "booking.reschedule.overlap"));
        await harness.Store.EnqueueAsync(OwnerId, RescheduleRequest("key-1"), Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.FailedCount);
        Assert.Equal(0, result.ConflictCount);
        Assert.Equal(OutboxOperationStatus.Failed,
            Assert.Single(await harness.Store.GetOperationsAsync(OwnerId)).Status);
    }

    [Fact]
    public async Task SyncAsync_RescheduleBooking_StartAtInPast_BecomesConflict()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Reschedule = (_, _) => Task.FromException(
            Api(HttpStatusCode.BadRequest, "booking.reschedule.startAt.inPast"));
        await harness.Store.EnqueueAsync(OwnerId, RescheduleRequest("key-1"), Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.ConflictCount);
        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Conflict, operation.Status);
        Assert.Equal(BookingId, operation.Conflict!.EntityId);
        Assert.Null(operation.Conflict.CurrentJson);
    }

    [Fact]
    public async Task SyncAsync_RescheduleBooking_NotFound_BecomesFailed()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Reschedule = (_, _) => Task.FromException(
            Api(HttpStatusCode.NotFound, "booking.notFound"));
        await harness.Store.EnqueueAsync(OwnerId, RescheduleRequest("key-1"), Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.FailedCount);
        Assert.Equal(OutboxOperationStatus.Failed,
            Assert.Single(await harness.Store.GetOperationsAsync(OwnerId)).Status);
    }

    [Fact]
    public async Task SyncAsync_BookingLockTimeoutCodes_StayPending()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Create = (_, _) => Task.FromException<Guid>(
            Api(HttpStatusCode.Conflict, "booking.add.deadlock"));
        harness.Bookings.Reschedule = (_, _) => Task.FromException(
            Api(HttpStatusCode.Conflict, "booking.reschedule.lockTimeout"));
        await harness.Store.EnqueueAsync(OwnerId, CreateRequest("key-1"), Start);
        await harness.Store.EnqueueAsync(OwnerId, RescheduleRequest("key-2"), Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(0, result.FailedCount);
        Assert.Equal(0, result.ConflictCount);
        Assert.Equal(2, result.PendingCount);
        Assert.All(
            await harness.Store.GetOperationsAsync(OwnerId),
            operation => Assert.Equal(OutboxOperationStatus.Pending, operation.Status));
    }

    [Fact]
    public async Task SyncAsync_NonBookingSuccess_DoesNotCreateReceipt()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);

        await harness.Store.EnqueueAsync(
            OwnerId,
            OutboxOperations.SetFavorite(BarberId, true) with { IdempotencyKey = "key-1" },
            Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.CompletedCount);
        Assert.Empty(await harness.Store.GetReceiptsAsync(OwnerId));
    }

    private static OutboxEnqueueRequest CreateRequest(string key) =>
        OutboxOperations.CreateBooking(
            BarberId,
            ServiceId,
            HairServiceId,
            SalonId,
            SlotDate,
            SlotStart,
            "  короче сзади  ",
            2400m) with { IdempotencyKey = key };

    private static OutboxEnqueueRequest RescheduleRequest(string key) =>
        OutboxOperations.RescheduleBooking(BookingId, SlotDate, SlotStart, Start.AddHours(-1))
            with { IdempotencyKey = key };

    private static CreateBookingPayload CreatePayload(OutboxEnqueueRequest request) =>
        JsonSerializer.Deserialize<CreateBookingPayload>(request.PayloadJson, ApiJson.Options)
        ?? throw new InvalidOperationException("Payload не разобран.");

    private static BarberSearchApiException Api(HttpStatusCode status, string code) =>
        new(status, "Request failed.", [code], new Dictionary<string, string[]>());
}
