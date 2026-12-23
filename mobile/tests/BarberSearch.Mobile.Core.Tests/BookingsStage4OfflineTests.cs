using System.Net;
using System.Text.Json;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Экран «Записи» этапа 4: ожидающее создание, ожидающий перенос, конфликты брони и
/// непрочитанные квитанции подтверждённых броней.
/// </summary>
/// <remarks>
/// Очередь и квитанции настоящие — <see cref="OutboxService"/> и
/// <see cref="IOutboxReceipts"/> над <see cref="InMemoryOutboxStore"/>, API подменён фейками
/// из <see cref="BookingsSyncHarness"/>. События очереди ViewModel обрабатывает напрямую:
/// страницы в Core-тестах нет.
/// </remarks>
public sealed class BookingsStage4OfflineTests
{
    [Fact]
    public async Task InitializeAsync_PendingCreateBooking_ShowsSyntheticAwaitingCard()
    {
        using var harness = new BookingsSyncHarness();
        var start = harness.Time.Now.AddDays(3);
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page([]));

        await EnqueueCreateAsync(harness, start);
        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.True(item.IsSynthetic);
        Assert.True(item.HasPendingCreate);
        Assert.True(item.HasPendingOperation);
        Assert.False(item.ShowPendingStatus);
        Assert.Equal(OutboxOperationKind.CreateBooking, item.PendingOperationKind);
        Assert.Equal("Ожидает подтверждения", item.StatusText);
        Assert.Equal("Ожидает подтверждения", item.PendingStatusText);
        Assert.Equal("Мастер Иван", item.BarberName);
        Assert.Equal("Стрижка", item.ServiceName);
        Assert.Equal("Барбершоп на Тверской", item.SalonName);
        Assert.Equal("Стрижка · Барбершоп на Тверской", item.ServiceAndSalonText);
        Assert.Equal(BarberText.Price(2500m), item.PriceText);
        Assert.Equal(
            Loc.T("Предварительная цена: {0}", BarberText.Price(2500m)),
            item.ProvisionalPriceText);
        Assert.True(item.IsPriceProvisional);
        Assert.Equal(start, item.StartAt);
        Assert.Null(item.UpdatedAt);
        Assert.False(item.CanCancel);
        Assert.False(item.CanReschedule);
        Assert.Empty(harness.ViewModel.HistoryGroups);
    }

    [Fact]
    public async Task InitializeAsync_PendingCreateWithoutSnapshotNames_ShowsNeutralFallbacks()
    {
        using var harness = new BookingsSyncHarness();
        var start = harness.Time.Now.AddDays(3);
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page([]));

        var result = await harness.Outbox.EnqueueAsync(OutboxOperations.CreateBooking(
            BookingsSyncHarness.BarberProfileId,
            BookingsSyncHarness.BarberServiceId,
            hairServiceId: null,
            BookingsSyncHarness.SalonId,
            DateOnly.FromDateTime(start.UtcDateTime),
            start,
            customerNote: null,
            expectedPrice: null));

        Assert.Equal(OutboxOperationOutcome.Enqueued, result.Outcome);

        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.Equal("Мастер", item.BarberName);
        Assert.Equal("Услуга", item.ServiceName);
        Assert.Equal("Салон", item.SalonName);
        Assert.Equal("Услуга · Салон", item.ServiceAndSalonText);
        Assert.Equal(string.Empty, item.PriceText);
        Assert.Equal(
            Loc.T("Цена уточняется после подтверждения."),
            item.ProvisionalPriceText);
        Assert.DoesNotContain(
            BookingsSyncHarness.BarberProfileId.ToString(),
            item.ServiceAndSalonText);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedCreateBooking_ReplacesSyntheticWithServerBooking()
    {
        using var harness = new BookingsSyncHarness();
        var start = harness.Time.Now.AddDays(3);
        var bookings = new List<BookingResponse>();
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page(bookings));

        await EnqueueCreateAsync(harness, start);
        await harness.ViewModel.InitializeAsync();

        Assert.True(Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups)).IsSynthetic);

        var newBookingId = Guid.NewGuid();
        bookings.Add(BookingsSyncHarness.Booking(
            newBookingId,
            start,
            updatedAt: start.AddMinutes(1)));

        var operation = Assert.Single(
            await harness.OutboxStore.GetOperationsAsync(BookingsSyncHarness.UserId));
        var completed = await harness.OutboxStore.CompleteWithReceiptAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            operation.Kind,
            operation.EntityKey,
            newBookingId,
            harness.Time.Now);

        Assert.NotNull(completed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, completed!));

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.False(item.IsSynthetic);
        Assert.Equal(newBookingId, item.Id);
        Assert.Equal(BookingStatus.Confirmed, item.Status);
        Assert.False(item.HasPendingOperation);
        Assert.NotNull(item.UpdatedAt);
        Assert.False(harness.ViewModel.HasReceipt);
        Assert.Null(harness.ViewModel.ReceiptMessage);
        Assert.NotNull(Assert.Single(
            await harness.OutboxStore.GetReceiptsAsync(BookingsSyncHarness.UserId)).SeenAt);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_ServerBookingAppears_RemovesSyntheticDuplicate()
    {
        using var harness = new BookingsSyncHarness();
        var start = harness.Time.Now.AddDays(3);
        var bookings = new List<BookingResponse>();
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page(bookings));

        await EnqueueCreateAsync(harness, start);
        await harness.ViewModel.InitializeAsync();

        Assert.True(Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups)).IsSynthetic);

        var realBookingId = Guid.NewGuid();
        bookings.Add(BookingsSyncHarness.Booking(realBookingId, start));

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings);

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.False(item.IsSynthetic);
        Assert.Equal(realBookingId, item.Id);
        Assert.Single(await harness.OutboxStore.GetOperationsAsync(BookingsSyncHarness.UserId));
    }

    [Fact]
    public async Task InitializeAsync_PendingReschedule_ShowsOldTimeAwaitingStatusAndBlocksActions()
    {
        using var harness = new BookingsSyncHarness();
        var oldStart = harness.Time.Now.AddDays(5);
        var newStart = oldStart.AddHours(2);
        var booking = BookingsSyncHarness.Booking(
            BookingsSyncHarness.UpcomingBookingId,
            oldStart,
            updatedAt: oldStart.AddDays(-1));
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page([booking]));

        await harness.Outbox.EnqueueAsync(OutboxOperations.RescheduleBooking(
            BookingsSyncHarness.UpcomingBookingId,
            DateOnly.FromDateTime(newStart.UtcDateTime),
            newStart,
            oldStart.AddDays(-1)));

        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.Equal(oldStart, item.StartAt);
        Assert.Equal(SalonClock.FormatTime(oldStart, null), item.TimeText);
        Assert.True(item.HasPendingReschedule);
        Assert.True(item.IsAwaitingConfirmation);
        Assert.True(item.ShowPendingStatus);
        Assert.Equal("Перенос ожидает подтверждения", item.PendingStatusText);
        Assert.Equal(newStart, item.ExpectedRescheduleStartAt);
        Assert.True(item.HasExpectedReschedule);
        Assert.Equal(
            string.Concat(
                Loc.T("Перенос ожидает подтверждения"),
                " — ",
                BookingText.Moment(newStart, null)),
            item.ExpectedRescheduleText);
        Assert.Equal("Подтверждена", item.StatusText);
        Assert.False(item.CanReschedule);
        Assert.True(item.HasPendingOperation);
        Assert.Null(await harness.ViewModel.CancelBookingAsync(item));
        Assert.Empty(harness.Bookings.CancelCalls);
        Assert.Single(await harness.OutboxStore.GetOperationsAsync(BookingsSyncHarness.UserId));

        var rescheduleRequested = false;
        harness.ViewModel.RescheduleRequested += (_, _) => rescheduleRequested = true;

        harness.ViewModel.RequestRescheduleCommand.Execute(item);

        Assert.False(rescheduleRequested);
    }

    [Fact]
    public async Task InitializeAsync_RescheduleBehindCancel_BlocksReschedule()
    {
        using var harness = new BookingsSyncHarness();
        var oldStart = harness.Time.Now.AddDays(5);
        var newStart = oldStart.AddHours(2);
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page([
                BookingsSyncHarness.Booking(BookingsSyncHarness.UpcomingBookingId, oldStart),
            ]));

        await harness.Outbox.EnqueueAsync(
            OutboxOperations.CancelBooking(BookingsSyncHarness.UpcomingBookingId));
        await harness.Outbox.EnqueueAsync(OutboxOperations.RescheduleBooking(
            BookingsSyncHarness.UpcomingBookingId,
            DateOnly.FromDateTime(newStart.UtcDateTime),
            newStart,
            null));

        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.Equal(OutboxOperationKind.BookingCancel, item.PendingOperationKind);
        Assert.Equal("Ожидает отправки", item.PendingStatusText);
        Assert.True(item.HasPendingReschedule);
        Assert.False(item.CanReschedule);
        Assert.True(item.HasExpectedReschedule);
        Assert.Equal(newStart, item.ExpectedRescheduleStartAt);
        Assert.Equal(
            string.Concat(
                Loc.T("Перенос ожидает подтверждения"),
                " — ",
                BookingText.Moment(newStart, null)),
            item.ExpectedRescheduleText);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedReschedule_AppliesNewServerTime()
    {
        using var harness = new BookingsSyncHarness();
        var oldStart = harness.Time.Now.AddDays(5);
        var newStart = oldStart.AddHours(2);
        var bookings = new List<BookingResponse>
        {
            BookingsSyncHarness.Booking(
                BookingsSyncHarness.UpcomingBookingId,
                oldStart,
                updatedAt: oldStart.AddDays(-1)),
        };
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page(bookings));

        await harness.Outbox.EnqueueAsync(OutboxOperations.RescheduleBooking(
            BookingsSyncHarness.UpcomingBookingId,
            DateOnly.FromDateTime(newStart.UtcDateTime),
            newStart,
            oldStart.AddDays(-1)));
        await harness.ViewModel.InitializeAsync();

        Assert.Equal(
            oldStart,
            Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups)).StartAt);

        bookings.Clear();
        bookings.Add(BookingsSyncHarness.Booking(
            BookingsSyncHarness.UpcomingBookingId,
            newStart,
            updatedAt: newStart.AddMinutes(1)));

        var operation = Assert.Single(
            await harness.OutboxStore.GetOperationsAsync(BookingsSyncHarness.UserId));
        var completed = await harness.OutboxStore.CompleteWithReceiptAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            operation.Kind,
            operation.EntityKey,
            BookingsSyncHarness.UpcomingBookingId,
            harness.Time.Now);

        Assert.NotNull(completed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, completed!));

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.Equal(newStart, item.StartAt);
        Assert.Equal(SalonClock.FormatTime(newStart, null), item.TimeText);
        Assert.False(item.HasPendingReschedule);
        Assert.False(item.HasPendingOperation);
        Assert.Null(item.ExpectedRescheduleStartAt);
        Assert.False(item.HasExpectedReschedule);
        Assert.Null(item.ExpectedRescheduleText);
        Assert.True(item.CanReschedule);
        Assert.NotNull(item.UpdatedAt);

        // Перенос не поглощается видимой строкой: результат показывается до подтверждения
        // человеком, даже если список уже успел перечитаться с новым временем.
        Assert.True(harness.ViewModel.HasReceipt);
        Assert.Equal("Время записи перенесено.", harness.ViewModel.ReceiptMessage);
        Assert.Null(Assert.Single(
            await harness.OutboxStore.GetReceiptsAsync(BookingsSyncHarness.UserId)).SeenAt);

        await harness.ViewModel.DismissReceiptCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.HasReceipt);
        Assert.Null(harness.ViewModel.ReceiptMessage);
        Assert.NotNull(Assert.Single(
            await harness.OutboxStore.GetReceiptsAsync(BookingsSyncHarness.UserId)).SeenAt);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedRescheduleRefreshFails_KeepsReceiptVisibleAndUnseen()
    {
        using var harness = new BookingsSyncHarness();
        var oldStart = harness.Time.Now.AddDays(5);
        var newStart = oldStart.AddHours(2);
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page([
                BookingsSyncHarness.Booking(
                    BookingsSyncHarness.UpcomingBookingId,
                    oldStart,
                    updatedAt: oldStart.AddDays(-1)),
            ]));

        await harness.Outbox.EnqueueAsync(OutboxOperations.RescheduleBooking(
            BookingsSyncHarness.UpcomingBookingId,
            DateOnly.FromDateTime(newStart.UtcDateTime),
            newStart,
            oldStart.AddDays(-1)));
        await harness.ViewModel.InitializeAsync();

        var operation = Assert.Single(
            await harness.OutboxStore.GetOperationsAsync(BookingsSyncHarness.UserId));
        var completed = await harness.OutboxStore.CompleteWithReceiptAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            operation.Kind,
            operation.EntityKey,
            BookingsSyncHarness.UpcomingBookingId,
            harness.Time.Now);

        Assert.NotNull(completed);

        var reloads = 0;
        harness.Bookings.GetBookings = (_, _, _) =>
        {
            Interlocked.Increment(ref reloads);

            return Task.FromException<PagedResponse<BookingResponse>>(
                new HttpRequestException("Сети нет."));
        };

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, completed!));

        Assert.Equal(1, reloads);

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        // Перечитывание не прошло: подтверждённое время в строке осталось старым, ожидание
        // снято, но результат переноса не потерян — квитанция видна и ещё не прочитана.
        Assert.Equal(oldStart, item.StartAt);
        Assert.Null(item.ExpectedRescheduleStartAt);
        Assert.False(item.HasExpectedReschedule);
        Assert.Null(item.ExpectedRescheduleText);
        Assert.False(item.HasPendingReschedule);
        Assert.False(item.HasPendingOperation);
        Assert.True(harness.ViewModel.HasReceipt);
        Assert.Equal("Время записи перенесено.", harness.ViewModel.ReceiptMessage);
        Assert.Null(Assert.Single(
            await harness.OutboxStore.GetReceiptsAsync(BookingsSyncHarness.UserId)).SeenAt);

        await harness.ViewModel.DismissReceiptCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.HasReceipt);
        Assert.NotNull(Assert.Single(
            await harness.OutboxStore.GetReceiptsAsync(BookingsSyncHarness.UserId)).SeenAt);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_FailedCreateBooking_ShowsNotSentReasonAndRetry()
    {
        using var harness = new BookingsSyncHarness();
        var start = harness.Time.Now.AddDays(3);
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page([]));

        await EnqueueCreateAsync(harness, start);
        await harness.ViewModel.InitializeAsync();

        var operation = Assert.Single(
            await harness.OutboxStore.GetOperationsAsync(BookingsSyncHarness.UserId));
        var failed = await harness.OutboxStore.MarkAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            OutboxOperationStatus.Failed,
            409,
            "booking.create.idempotencyKeyConflict",
            ["booking.create.idempotencyKeyConflict"],
            null,
            harness.Time.Now);

        Assert.NotNull(failed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.True(item.IsSynthetic);
        Assert.True(item.HasPendingFailure);
        Assert.False(item.HasPendingConflict);
        Assert.Equal("Не отправлено", item.PendingStatusText);
        Assert.Equal("Не отправлено", item.StatusText);
        Assert.Equal("Не удалось создать запись.", item.PendingFailureText);
        Assert.Equal(operation.Id, item.PendingOperationId);

        await harness.ViewModel.RetryPendingAsync(item);

        var retried = Assert.Single(
            await harness.OutboxStore.GetOperationsAsync(BookingsSyncHarness.UserId));
        var after = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.Equal(OutboxOperationStatus.Pending, retried.Status);
        Assert.Equal(operation.IdempotencyKey, retried.IdempotencyKey);
        Assert.True(after.IsSynthetic);
        Assert.False(after.HasPendingFailure);
        Assert.Equal("Ожидает подтверждения", after.PendingStatusText);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_ConflictCreateBooking_ShowsDecisionAndRaisesBookingConflict()
    {
        using var harness = new BookingsSyncHarness();
        var start = harness.Time.Now.AddDays(3);
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page([]));

        await EnqueueCreateAsync(harness, start);
        await harness.ViewModel.InitializeAsync();

        var operation = Assert.Single(
            await harness.OutboxStore.GetOperationsAsync(BookingsSyncHarness.UserId));
        var payload = JsonSerializer.Deserialize<CreateBookingPayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);

        await harness.OutboxStore.ClaimAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            harness.Time.Now);

        var conflict = new OutboxConflict(
            "booking.add.overlap",
            "bookings",
            payload!.RequestId,
            null,
            CurrentDeleted: false,
            CurrentJson: null);
        var conflicted = await harness.OutboxStore.MarkConflictAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            conflict,
            409,
            "booking.add.overlap",
            ["booking.add.overlap"],
            harness.Time.Now);

        Assert.NotNull(conflicted);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Conflict, conflicted!));

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.True(item.IsSynthetic);
        Assert.True(item.HasPendingConflict);
        Assert.False(item.HasPendingFailure);
        Assert.Equal("Нужно решить", item.PendingStatusText);
        Assert.Equal("Нужно решить", item.StatusText);
        Assert.Equal("Слот уже занят. Выберите другое время.", item.PendingConflictText);
        Assert.Equal(operation.Id, item.PendingOperationId);
        Assert.Equal(OutboxOperationKind.CreateBooking, item.PendingOperationKind);

        Guid? bookingConflict = null;
        Guid? genericConflict = null;
        harness.ViewModel.BookingConflictRequested += (_, id) => bookingConflict = id;
        harness.ViewModel.ResolveConflictRequested += (_, id) => genericConflict = id;

        harness.ViewModel.ResolveConflictCommand.Execute(item);

        Assert.Equal(operation.Id, bookingConflict);
        Assert.Null(genericConflict);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_ConflictReschedule_KeepsOldTimeAndRaisesBookingConflict()
    {
        using var harness = new BookingsSyncHarness();
        var oldStart = harness.Time.Now.AddDays(5);
        var newStart = oldStart.AddHours(2);
        var booking = BookingsSyncHarness.Booking(
            BookingsSyncHarness.UpcomingBookingId,
            oldStart,
            updatedAt: oldStart.AddDays(-1));
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page([booking]));

        await harness.Outbox.EnqueueAsync(OutboxOperations.RescheduleBooking(
            BookingsSyncHarness.UpcomingBookingId,
            DateOnly.FromDateTime(newStart.UtcDateTime),
            newStart,
            oldStart.AddDays(-1)));
        await harness.ViewModel.InitializeAsync();

        var operation = Assert.Single(
            await harness.OutboxStore.GetOperationsAsync(BookingsSyncHarness.UserId));

        await harness.OutboxStore.ClaimAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            harness.Time.Now);

        var conflict = new OutboxConflict(
            "booking.reschedule.overlap",
            "bookings",
            BookingsSyncHarness.UpcomingBookingId,
            null,
            CurrentDeleted: false,
            CurrentJson: null);
        var conflicted = await harness.OutboxStore.MarkConflictAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            conflict,
            409,
            "booking.reschedule.overlap",
            ["booking.reschedule.overlap"],
            harness.Time.Now);

        Assert.NotNull(conflicted);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Conflict, conflicted!));

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.Equal(oldStart, item.StartAt);
        Assert.True(item.HasPendingReschedule);
        Assert.True(item.HasPendingConflict);
        Assert.Equal("Нужно решить", item.PendingStatusText);
        Assert.Equal("Слот уже занят. Выберите другое время.", item.PendingConflictText);
        Assert.False(item.CanReschedule);

        Guid? bookingConflict = null;
        Guid? genericConflict = null;
        harness.ViewModel.BookingConflictRequested += (_, id) => bookingConflict = id;
        harness.ViewModel.ResolveConflictRequested += (_, id) => genericConflict = id;

        harness.ViewModel.ResolveConflictCommand.Execute(item);

        Assert.Equal(operation.Id, bookingConflict);
        Assert.Null(genericConflict);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_FailedReschedule_ShowsNotSentAndKeepsOldTime()
    {
        using var harness = new BookingsSyncHarness();
        var oldStart = harness.Time.Now.AddDays(5);
        var newStart = oldStart.AddHours(2);
        var booking = BookingsSyncHarness.Booking(
            BookingsSyncHarness.UpcomingBookingId,
            oldStart,
            updatedAt: oldStart.AddDays(-1));
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page([booking]));

        await harness.Outbox.EnqueueAsync(OutboxOperations.RescheduleBooking(
            BookingsSyncHarness.UpcomingBookingId,
            DateOnly.FromDateTime(newStart.UtcDateTime),
            newStart,
            oldStart.AddDays(-1)));
        await harness.ViewModel.InitializeAsync();

        var operation = Assert.Single(
            await harness.OutboxStore.GetOperationsAsync(BookingsSyncHarness.UserId));
        var failed = await harness.OutboxStore.MarkAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            OutboxOperationStatus.Failed,
            409,
            "booking.reschedule.idempotencyConflict",
            ["booking.reschedule.idempotencyConflict"],
            null,
            harness.Time.Now);

        Assert.NotNull(failed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.Equal(oldStart, item.StartAt);
        Assert.Equal(newStart, item.ExpectedRescheduleStartAt);
        Assert.True(item.HasExpectedReschedule);
        Assert.Equal(
            string.Concat(
                Loc.T("Перенос ожидает подтверждения"),
                " — ",
                BookingText.Moment(newStart, null)),
            item.ExpectedRescheduleText);
        Assert.True(item.HasPendingFailure);
        Assert.Equal("Не отправлено", item.PendingStatusText);
        Assert.Equal("Не удалось перенести запись.", item.PendingFailureText);
        Assert.False(item.CanReschedule);
    }

    [Fact]
    public async Task InitializeAsync_UnseenCreateReceipt_ShowsResultAndDismissMarksSeen()
    {
        using var harness = new BookingsSyncHarness();
        var start = harness.Time.Now.AddDays(3);
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page([]));

        var operation = await EnqueueCreateAsync(harness, start);
        var completed = await harness.OutboxStore.CompleteWithReceiptAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            operation.Kind,
            operation.EntityKey,
            Guid.NewGuid(),
            harness.Time.Now);

        Assert.NotNull(completed);

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.HasReceipt);
        Assert.Equal("Запись подтверждена.", harness.ViewModel.ReceiptMessage);

        await harness.ViewModel.DismissReceiptCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.HasReceipt);
        Assert.Null(harness.ViewModel.ReceiptMessage);
        Assert.NotNull(Assert.Single(
            await harness.OutboxStore.GetReceiptsAsync(BookingsSyncHarness.UserId)).SeenAt);
    }

    [Fact]
    public async Task InitializeAsync_UnseenRescheduleReceipt_ShowsRescheduledText()
    {
        using var harness = new BookingsSyncHarness();
        var start = harness.Time.Now.AddDays(5);
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page([]));

        await harness.Outbox.EnqueueAsync(OutboxOperations.RescheduleBooking(
            BookingsSyncHarness.UpcomingBookingId,
            DateOnly.FromDateTime(start.UtcDateTime),
            start,
            null));

        var operation = Assert.Single(
            await harness.OutboxStore.GetOperationsAsync(BookingsSyncHarness.UserId));
        var completed = await harness.OutboxStore.CompleteWithReceiptAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            operation.Kind,
            operation.EntityKey,
            BookingsSyncHarness.UpcomingBookingId,
            harness.Time.Now);

        Assert.NotNull(completed);

        await harness.ViewModel.InitializeAsync();

        Assert.Equal("Время записи перенесено.", harness.ViewModel.ReceiptMessage);
        Assert.True(harness.ViewModel.HasReceipt);
    }

    [Fact]
    public async Task InitializeAsync_ReceiptForVisibleBooking_IsSuppressedAndMarkedSeen()
    {
        using var harness = new BookingsSyncHarness();
        var start = harness.Time.Now.AddDays(3);
        var bookingId = Guid.NewGuid();
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page([
                BookingsSyncHarness.Booking(bookingId, start),
            ]));

        var operation = await EnqueueCreateAsync(harness, start);
        var completed = await harness.OutboxStore.CompleteWithReceiptAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            operation.Kind,
            operation.EntityKey,
            bookingId,
            harness.Time.Now);

        Assert.NotNull(completed);

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.HasReceipt);
        Assert.Null(harness.ViewModel.ReceiptMessage);
        Assert.Equal(
            bookingId,
            Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups)).Id);
        Assert.NotNull(Assert.Single(
            await harness.OutboxStore.GetReceiptsAsync(BookingsSyncHarness.UserId)).SeenAt);
    }

    [Fact]
    public async Task InitializeAsync_OtherOwnerReceipt_IsNotShown()
    {
        using var harness = new BookingsSyncHarness();
        var start = harness.Time.Now.AddDays(3);
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page([]));

        var otherOwnerId = Guid.NewGuid();
        var otherRequest = OutboxOperations.RescheduleBooking(
            Guid.NewGuid(),
            DateOnly.FromDateTime(start.UtcDateTime),
            start,
            null) with
        {
            IdempotencyKey = "other-owner-key",
        };
        var otherOperation = await harness.OutboxStore.EnqueueAsync(
            otherOwnerId,
            otherRequest,
            harness.Time.Now);
        var otherReceipt = await harness.OutboxStore.CompleteWithReceiptAsync(
            otherOwnerId,
            otherOperation.Id,
            otherOperation.Kind,
            otherOperation.EntityKey,
            Guid.NewGuid(),
            harness.Time.Now);

        Assert.NotNull(otherReceipt);

        var currentOperation = await EnqueueCreateAsync(harness, start);
        var currentReceipt = await harness.OutboxStore.CompleteWithReceiptAsync(
            BookingsSyncHarness.UserId,
            currentOperation.Id,
            currentOperation.Kind,
            currentOperation.EntityKey,
            Guid.NewGuid(),
            harness.Time.Now);

        Assert.NotNull(currentReceipt);

        await harness.ViewModel.InitializeAsync();

        Assert.Equal("Запись подтверждена.", harness.ViewModel.ReceiptMessage);
        Assert.Null(Assert.Single(
            await harness.OutboxStore.GetReceiptsAsync(otherOwnerId)).SeenAt);
        Assert.Null(Assert.Single(
            await harness.OutboxStore.GetReceiptsAsync(BookingsSyncHarness.UserId)).SeenAt);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_KeepsReceiptInStorageAndHidesIt()
    {
        using var harness = new BookingsSyncHarness();
        var start = harness.Time.Now.AddDays(3);
        var operation = await EnqueueCreateAsync(harness, start);
        var completed = await harness.OutboxStore.CompleteWithReceiptAsync(
            BookingsSyncHarness.UserId,
            operation.Id,
            operation.Kind,
            operation.EntityKey,
            Guid.NewGuid(),
            harness.Time.Now);

        Assert.NotNull(completed);

        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromException<PagedResponse<BookingResponse>>(
                new BarberSearchApiException(
                    HttpStatusCode.Unauthorized,
                    "expired",
                    ["auth.unauthorized"],
                    new Dictionary<string, string[]>()));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.IsSignedIn);
        Assert.True(harness.ViewModel.ShowGate);
        Assert.False(harness.ViewModel.HasReceipt);
        Assert.Null(Assert.Single(
            await harness.OutboxStore.GetReceiptsAsync(BookingsSyncHarness.UserId)).SeenAt);
    }

    [Fact]
    public async Task OutboxClearCurrentOwnerAsync_ExplicitLogout_RemovesOnlyCurrentOwnerReceipts()
    {
        using var harness = new BookingsSyncHarness();
        var start = harness.Time.Now.AddDays(3);
        var otherOwnerId = Guid.NewGuid();
        var otherRequest = OutboxOperations.CreateBooking(
            BookingsSyncHarness.BarberProfileId,
            BookingsSyncHarness.BarberServiceId,
            hairServiceId: null,
            BookingsSyncHarness.SalonId,
            DateOnly.FromDateTime(start.UtcDateTime),
            start,
            customerNote: null,
            expectedPrice: null) with
        {
            IdempotencyKey = "other-owner-create-key",
        };
        var otherOperation = await harness.OutboxStore.EnqueueAsync(
            otherOwnerId,
            otherRequest,
            harness.Time.Now);
        await harness.OutboxStore.CompleteWithReceiptAsync(
            otherOwnerId,
            otherOperation.Id,
            otherOperation.Kind,
            otherOperation.EntityKey,
            Guid.NewGuid(),
            harness.Time.Now);

        var currentOperation = await EnqueueCreateAsync(harness, start);
        await harness.OutboxStore.CompleteWithReceiptAsync(
            BookingsSyncHarness.UserId,
            currentOperation.Id,
            currentOperation.Kind,
            currentOperation.EntityKey,
            Guid.NewGuid(),
            harness.Time.Now);

        await harness.Outbox.ClearCurrentOwnerAsync();

        Assert.Empty(await harness.OutboxStore.GetReceiptsAsync(BookingsSyncHarness.UserId));
        Assert.Single(await harness.OutboxStore.GetReceiptsAsync(otherOwnerId));
    }

    [Fact]
    public async Task InitializeAsync_PendingCancel_KeepsStageTwoPendingStatus()
    {
        using var harness = new BookingsSyncHarness();
        harness.Bookings.GetBookings = (_, _, _) =>
            Task.FromResult(BookingsSyncHarness.Page([
                BookingsSyncHarness.Booking(BookingsSyncHarness.UpcomingBookingId),
            ]));

        await harness.Outbox.EnqueueAsync(
            OutboxOperations.CancelBooking(BookingsSyncHarness.UpcomingBookingId));
        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.False(item.IsSynthetic);
        Assert.Equal(OutboxOperationKind.BookingCancel, item.PendingOperationKind);
        Assert.Equal("Ожидает отправки", item.PendingStatusText);
        Assert.True(item.ShowPendingStatus);
        Assert.True(item.HasPendingOperation);
    }

    private static OutboxEnqueueRequest CreateRequest(DateTimeOffset start) =>
        OutboxOperations.CreateBooking(
            BookingsSyncHarness.BarberProfileId,
            BookingsSyncHarness.BarberServiceId,
            hairServiceId: null,
            BookingsSyncHarness.SalonId,
            DateOnly.FromDateTime(start.UtcDateTime),
            start,
            customerNote: null,
            expectedPrice: 2500m,
            barberName: "Мастер Иван",
            serviceName: "Стрижка",
            salonName: "Барбершоп на Тверской",
            salonTimeZoneId: "Europe/Moscow");

    private static async Task<OutboxOperation> EnqueueCreateAsync(
        BookingsSyncHarness harness,
        DateTimeOffset start)
    {
        var result = await harness.Outbox.EnqueueAsync(CreateRequest(start));

        Assert.Equal(OutboxOperationOutcome.Enqueued, result.Outcome);

        return Assert.Single(
            await harness.OutboxStore.GetOperationsAsync(BookingsSyncHarness.UserId));
    }
}
