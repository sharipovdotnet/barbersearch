using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Конфликт отмены записи на экране «Записи»: строка показывает «Нужно решить» и «Решить»,
/// старые «Повторить»/«Удалить» остаются только у Failed, а успех отмены не показывается.
/// </summary>
/// <remarks>
/// Очередь настоящая — <see cref="OutboxService"/> над <see cref="InMemoryOutboxStore"/>;
/// конфликт создаётся переводом строки в полёт и затем в <c>Conflict</c>, как это делает
/// движок синхронизации.
/// </remarks>
public sealed class BookingsConflictTests
{
    [Fact]
    public async Task OnOutboxChangedAsync_ConflictCancel_ShowsDecisionAndResolve()
    {
        using var harness = new BookingsSyncHarness();
        var operation = await EnqueueConflictAsync(harness);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Conflict, operation));

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.True(item.HasPendingOperation);
        Assert.True(item.HasPendingConflict);
        Assert.Equal("Нужно решить", item.PendingStatusText);
        Assert.Equal(
            "Запись изменилась на сервере, пока приложение было без сети.",
            item.PendingConflictText);
        Assert.False(item.HasPendingFailure);
        Assert.Null(item.PendingFailureText);
        Assert.Null(harness.ViewModel.Announcement);
        Assert.False(harness.ViewModel.IsAnnouncementVisible);

        Guid? requested = null;
        harness.ViewModel.ResolveConflictRequested += (_, operationId) => requested = operationId;

        harness.ViewModel.ResolveConflictCommand.Execute(item);

        Assert.Equal(operation.Id, requested);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_ConflictCancel_DoesNotShowCancelledSuccess()
    {
        using var harness = new BookingsSyncHarness();
        var operation = await EnqueueConflictAsync(harness);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Conflict, operation));

        Assert.Null(harness.ViewModel.Announcement);
        Assert.False(harness.ViewModel.IsAnnouncementVisible);
        Assert.NotEmpty(harness.ViewModel.UpcomingGroups);
        Assert.DoesNotContain(
            harness.ViewModel.UpcomingGroups.SelectMany(group => group),
            item => item.Status == BookingStatus.Cancelled);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_FailedCancel_KeepsRetryAndDelete()
    {
        using var harness = new BookingsSyncHarness();
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            BookingsSyncHarness.Page([BookingsSyncHarness.Booking(BookingsSyncHarness.UpcomingBookingId)]));
        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.Null(await harness.ViewModel.CancelBookingAsync(item));

        var operation = Assert.Single(await harness.OutboxStore.GetOperationsAsync(BookingsSyncHarness.UserId));
        var failed = await harness.OutboxStore.MarkAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            OutboxOperationStatus.Failed,
            409,
            "booking.cancel.invalidStatus",
            ["booking.cancel.invalidStatus"],
            null,
            harness.Time.Now);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        var current = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.True(current.HasPendingFailure);
        Assert.False(current.HasPendingConflict);
        Assert.Null(current.PendingConflictText);
        Assert.Equal("Не отправлено", current.PendingStatusText);
        Assert.Equal("Запись уже нельзя отменить.", current.PendingFailureText);

        var requested = false;
        harness.ViewModel.ResolveConflictRequested += (_, _) => requested = true;

        harness.ViewModel.ResolveConflictCommand.Execute(current);

        Assert.False(requested);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_ConflictCancel_PreservesDecisionOverlay()
    {
        using var harness = new BookingsSyncHarness();
        var operation = await EnqueueConflictAsync(harness);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Conflict, operation));
        harness.Bookings.Requests.Clear();

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings);

        Assert.Single(harness.Bookings.Requests);

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.True(item.HasPendingConflict);
        Assert.Equal("Нужно решить", item.PendingStatusText);
        Assert.False(item.HasPendingFailure);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_DeletedConflict_RefreshesServerState()
    {
        using var harness = new BookingsSyncHarness();
        var operation = await EnqueueConflictAsync(harness);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Conflict, operation));

        var deleted = await harness.OutboxStore.DeleteAsync(BookingsSyncHarness.UserId, operation.Id);
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(BookingsSyncHarness.Page([]));
        harness.Bookings.Requests.Clear();

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Deleted, deleted!));

        Assert.NotNull(deleted);
        Assert.Equal(OutboxOperationStatus.Conflict, deleted!.Status);
        Assert.Single(harness.Bookings.Requests);
        Assert.Empty(harness.ViewModel.UpcomingGroups);
        Assert.Null(harness.ViewModel.Announcement);
    }

    private static async Task<OutboxOperation> EnqueueConflictAsync(BookingsSyncHarness harness)
    {
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            BookingsSyncHarness.Page([BookingsSyncHarness.Booking(BookingsSyncHarness.UpcomingBookingId)]));
        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.Null(await harness.ViewModel.CancelBookingAsync(item));

        var operation = Assert.Single(
            await harness.OutboxStore.GetOperationsAsync(BookingsSyncHarness.UserId));

        await harness.OutboxStore.ClaimAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            harness.Time.Now);

        var conflict = new OutboxConflict(
            "booking.cancel.invalidStatus",
            "bookings",
            BookingsSyncHarness.UpcomingBookingId,
            harness.Time.Now,
            CurrentDeleted: false,
            CurrentJson: null);
        var conflicted = await harness.OutboxStore.MarkConflictAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            conflict,
            409,
            "booking.cancel.invalidStatus",
            ["booking.cancel.invalidStatus"],
            harness.Time.Now);

        Assert.NotNull(conflicted);
        Assert.Equal(OutboxOperationStatus.Conflict, conflicted!.Status);

        return conflicted;
    }
}
