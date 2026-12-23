using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Наложение незавершённых броней на сетку слотов и признак ожидающего переноса.
/// </summary>
public sealed class BookingSlotOverlayTests
{
    private static readonly Guid OwnerId = Guid.Parse("9f300000-0000-4000-8000-000000000001");
    private static readonly Guid BarberId = Guid.Parse("9f300000-0000-4000-8000-0000000000b1");
    private static readonly Guid ServiceId = Guid.Parse("9f300000-0000-4000-8000-0000000000b2");
    private static readonly Guid HairServiceId = Guid.Parse("9f300000-0000-4000-8000-0000000000b3");
    private static readonly Guid SalonId = Guid.Parse("9f300000-0000-4000-8000-0000000000c1");
    private static readonly Guid BookingId = Guid.Parse("9f300000-0000-4000-8000-0000000000d1");
    private static readonly DateOnly SlotDate = new(2026, 12, 20);
    private static readonly DateTimeOffset SlotStart = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(OutboxOperationStatus.Pending)]
    [InlineData(OutboxOperationStatus.InFlight)]
    [InlineData(OutboxOperationStatus.Failed)]
    [InlineData(OutboxOperationStatus.Conflict)]
    public async Task ExcludePendingCreateSlots_MatchingSlot_RemovedForAnyStatus(
        OutboxOperationStatus status)
    {
        var slot = Slot(SlotStart);
        var request = OutboxOperations.CreateBooking(
            BarberId,
            ServiceId,
            HairServiceId,
            SalonId,
            SlotDate,
            SlotStart,
            null,
            2400m) with { IdempotencyKey = "key-1" };
        var operation = Operation(request, status);

        var result = BookingSlotOverlay.ExcludePendingCreateSlots(
            [slot],
            [operation],
            BarberId,
            SalonId,
            HairServiceId,
            SlotDate);

        Assert.Empty(result);
    }

    [Fact]
    public void ExcludePendingCreateSlots_OtherDayOrService_Remains()
    {
        var request = OutboxOperations.CreateBooking(
            BarberId,
            ServiceId,
            HairServiceId,
            SalonId,
            SlotDate,
            SlotStart,
            null,
            2400m) with { IdempotencyKey = "key-1" };
        var operation = Operation(request, OutboxOperationStatus.Pending);
        var matching = Slot(SlotStart);
        var otherSlot = Slot(SlotStart.AddHours(1));

        var result = BookingSlotOverlay.ExcludePendingCreateSlots(
            [matching, otherSlot],
            [operation],
            BarberId,
            SalonId,
            HairServiceId,
            SlotDate);

        Assert.Single(result);
        Assert.Same(otherSlot, result[0]);

        var otherDate = BookingSlotOverlay.ExcludePendingCreateSlots(
            [Slot(SlotStart)],
            [operation],
            BarberId,
            SalonId,
            HairServiceId,
            SlotDate.AddDays(1));

        Assert.Single(otherDate);

        var otherHairService = BookingSlotOverlay.ExcludePendingCreateSlots(
            [Slot(SlotStart)],
            [operation],
            BarberId,
            SalonId,
            null,
            SlotDate);

        Assert.Single(otherHairService);
    }

    [Fact]
    public void ExcludePendingCreateSlots_BrokenPayload_IsIgnored()
    {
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
        var slot = Slot(SlotStart);

        var result = BookingSlotOverlay.ExcludePendingCreateSlots(
            [slot],
            [operation],
            BarberId,
            SalonId,
            HairServiceId,
            SlotDate);

        Assert.Single(result);
    }

    [Fact]
    public void HasPendingReschedule_SameBookingAnyStatus_ReturnsTrue()
    {
        var request = OutboxOperations.RescheduleBooking(BookingId, SlotDate, SlotStart, null)
            with { IdempotencyKey = "key-1" };

        foreach (var status in new[]
                 {
                     OutboxOperationStatus.Pending,
                     OutboxOperationStatus.InFlight,
                     OutboxOperationStatus.Failed,
                     OutboxOperationStatus.Conflict,
                 })
        {
            Assert.True(BookingSlotOverlay.HasPendingReschedule(
                [Operation(request, status)],
                BookingId));
        }
    }

    [Fact]
    public void HasPendingReschedule_OtherBookingOrKind_ReturnsFalse()
    {
        var request = OutboxOperations.RescheduleBooking(BookingId, SlotDate, SlotStart, null)
            with { IdempotencyKey = "key-1" };
        var cancel = OutboxOperations.CancelBooking(BookingId) with { IdempotencyKey = "key-2" };

        Assert.False(BookingSlotOverlay.HasPendingReschedule(
            [Operation(request, OutboxOperationStatus.Pending)],
            Guid.NewGuid()));
        Assert.False(BookingSlotOverlay.HasPendingReschedule(
            [Operation(cancel, OutboxOperationStatus.Pending)],
            BookingId));
    }

    [Fact]
    public void TryReadCreateBooking_OldPayloadWithoutNames_ReturnsEmptyNames()
    {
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
              "slotDate": "2026-12-20",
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

        Assert.True(BookingSlotOverlay.TryReadCreateBooking(operation, out var payload));
        Assert.Null(payload.BarberName);
        Assert.Null(payload.ServiceName);
        Assert.Null(payload.SalonName);
    }

    private static OutboxOperation Operation(
        OutboxEnqueueRequest request,
        OutboxOperationStatus status) =>
        new(
            Guid.NewGuid(),
            OwnerId,
            request.Kind,
            request.EntityKey,
            request.PayloadJson,
            request.IdempotencyKey ?? "key",
            status,
            0,
            Now,
            Now,
            null,
            null,
            null,
            []);

    private static BarberSlotResponse Slot(DateTimeOffset start) =>
        new(start, start.AddMinutes(30));
}
