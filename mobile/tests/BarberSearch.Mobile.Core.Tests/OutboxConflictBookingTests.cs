using System.Net;
using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Конфликты брони в движке: снимок current, окончательные коды и блокировка FIFO.
/// </summary>
public sealed class OutboxConflictBookingTests
{
    private static readonly Guid OwnerId = Guid.Parse("9f500000-0000-4000-8000-000000000001");
    private static readonly Guid BookingId = Guid.Parse("9f500000-0000-4000-8000-0000000000d1");
    private static readonly Guid OtherBookingId = Guid.Parse("9f500000-0000-4000-8000-0000000000d2");
    private static readonly DateOnly SlotDate = new(2026, 12, 20);
    private static readonly DateTimeOffset SlotStart = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RescheduleConflict_BlocksQueuedCancelOfSameBooking()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Reschedule = (_, _) => Task.FromException(
            Conflict("booking.reschedule.overlap", BookingId));
        await harness.Store.EnqueueAsync(
            OwnerId,
            OutboxOperations.RescheduleBooking(BookingId, SlotDate, SlotStart, null)
                with { IdempotencyKey = "key-1" },
            Start);
        await harness.Store.EnqueueAsync(
            OwnerId,
            OutboxOperations.CancelBooking(BookingId) with { IdempotencyKey = "key-2" },
            Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.ConflictCount);
        Assert.Empty(harness.Bookings.CancelCalls);
        var operations = await harness.Store.GetOperationsAsync(OwnerId);

        Assert.Equal(OutboxOperationStatus.Conflict, operations[0].Status);
        Assert.Equal(OutboxOperationKind.RescheduleBooking, operations[0].Kind);
        Assert.Equal(OutboxOperationKind.BookingCancel, operations[1].Kind);
        Assert.Equal(OutboxOperationStatus.Pending, operations[1].Status);
    }

    [Fact]
    public async Task RescheduleIdempotencyConflictWithCurrent_BecomesFailed()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Reschedule = (_, _) => Task.FromException(
            Conflict("booking.reschedule.idempotencyConflict", BookingId));
        await harness.Store.EnqueueAsync(
            OwnerId,
            OutboxOperations.RescheduleBooking(BookingId, SlotDate, SlotStart, null)
                with { IdempotencyKey = "key-1" },
            Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.FailedCount);
        Assert.Equal(0, result.ConflictCount);
        Assert.Equal(
            OutboxOperationStatus.Failed,
            Assert.Single(await harness.Store.GetOperationsAsync(OwnerId)).Status);
    }

    [Fact]
    public async Task RescheduleVersionConflictWithCurrent_StoresCurrentVersion()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var serverVersion = Start.AddMinutes(30);
        harness.Bookings.Reschedule = (_, _) => Task.FromException(
            new BarberSearchApiException(
                HttpStatusCode.Conflict,
                "The booking has changed.",
                ["booking.update.concurrencyConflict"],
                new Dictionary<string, string[]>(),
                current: JsonSerializer.SerializeToElement(
                    new
                    {
                        resource = "bookings",
                        id = BookingId,
                        updatedAt = serverVersion,
                        data = new { id = BookingId, status = "Confirmed" },
                    },
                    ApiJson.Options)));
        await harness.Store.EnqueueAsync(
            OwnerId,
            OutboxOperations.RescheduleBooking(BookingId, SlotDate, SlotStart, Start.AddHours(-1))
                with { IdempotencyKey = "key-1" },
            Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.ConflictCount);
        var operation = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(OutboxOperationStatus.Conflict, operation.Status);
        Assert.Equal(serverVersion, operation.Conflict!.CurrentUpdatedAt);
        Assert.Equal(BookingId, operation.Conflict.EntityId);
    }

    [Fact]
    public async Task ConflictOnOneBooking_DoesNotBlockOtherBooking()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        harness.Bookings.Reschedule = (call, _) => call.BookingId == BookingId
            ? Task.FromException(Conflict("booking.reschedule.overlap", BookingId))
            : Task.CompletedTask;
        await harness.Store.EnqueueAsync(
            OwnerId,
            OutboxOperations.RescheduleBooking(BookingId, SlotDate, SlotStart, null)
                with { IdempotencyKey = "key-1" },
            Start);
        await harness.Store.EnqueueAsync(
            OwnerId,
            OutboxOperations.RescheduleBooking(OtherBookingId, SlotDate, SlotStart, null)
                with { IdempotencyKey = "key-2" },
            Start);

        var result = await harness.Sync.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, result.ConflictCount);
        Assert.Equal(1, result.CompletedCount);
        Assert.Equal(2, harness.Bookings.RescheduleCalls.Count);
        Assert.Single(await harness.Store.GetReceiptsAsync(OwnerId));
    }

    private static BarberSearchApiException Conflict(string code, Guid bookingId) =>
        new(
            HttpStatusCode.Conflict,
            "The booking conflict.",
            [code],
            new Dictionary<string, string[]>(),
            current: JsonSerializer.SerializeToElement(
                new
                {
                    resource = "bookings",
                    id = bookingId,
                    updatedAt = Start,
                    data = new { id = bookingId, status = "Confirmed" },
                },
                ApiJson.Options));
}
