using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.Bookings.CreateBooking;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api.Bookings;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Экран переноса с кэшем слотов и очередью: свежесть сетки, ожидаемая версия, запрет
/// второго переноса и отложенное применение нового времени.
/// </summary>
/// <remarks>
/// <para>
/// Очередь здесь настоящая — <see cref="OutboxService"/> поверх
/// <see cref="InMemoryOutboxStore"/>: только так видно, что ключ идемпотентности создаёт сама
/// очередь, а payload и ожидаемая версия доходят до строки без подмены экраном.
/// </para>
/// <para>
/// Кэш слотов подменён: экран не должен знать про TTL и свежесть, он лишь показывает
/// предупреждение и запрещает отправку при <see cref="SlotCacheFreshness.Unavailable"/>.
/// </para>
/// </remarks>
public sealed class RescheduleStage4OutboxTests
{
    private const string CachedWarning =
        "Свободное время из кэша — оно может быть уже занято.";
    private const string StaleWarning =
        "Свободное время устарело. Подключитесь к сети.";
    private const string PendingText = "Перенос ожидает подтверждения";
    private const string SubmitFailedText = "Не удалось перенести запись.";
    private const string SessionExpiredText = "Сессия истекла — войдите снова.";

    private static readonly Guid BookingId = Guid.Parse("9e300000-0000-4000-8000-000000000001");
    private static readonly Guid UserId = Guid.Parse("9e300000-0000-4000-8000-000000000002");
    private static readonly Guid BarberProfileId = Guid.Parse("9e300000-0000-4000-8000-000000000003");
    private static readonly Guid BarberServiceId = Guid.Parse("9e300000-0000-4000-8000-000000000004");
    private static readonly Guid HairServiceId = Guid.Parse("9e300000-0000-4000-8000-000000000005");
    private static readonly Guid SalonId = Guid.Parse("9e300000-0000-4000-8000-000000000006");

    private static readonly DateTimeOffset Now = new(2026, 11, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset VisitStartAt = new(2026, 11, 15, 15, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset VisitEndAt = new(2026, 11, 15, 16, 15, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Version = new(2026, 11, 14, 9, 30, 0, TimeSpan.Zero);

    private static readonly DateOnly VisitDate = new(2026, 11, 15);
    private static readonly DateOnly NextDate = new(2026, 11, 16);

    [Fact]
    public async Task LoadSlots_CachedFresh_ShowsCacheWarningAndUsesCache()
    {
        var harness = new Harness();
        harness.SlotCache.Reschedule = date => Task.FromResult(
            new SlotCacheResult(
                WorkingDay(date, SlotAt(date)),
                SlotCacheFreshness.CachedFresh,
                Now.AddMinutes(-1)));

        await harness.ViewModel.LoadSlotsAsync();

        Assert.Equal(CachedWarning, harness.ViewModel.SlotsNotice);
        Assert.True(harness.ViewModel.HasSlotsNotice);
        Assert.False(harness.ViewModel.IsSlotsUnavailable);
        Assert.True(harness.ViewModel.CanSelectSlots);
        Assert.Equal(SlotAt(VisitDate).StartAt, Assert.Single(harness.ViewModel.Slots).StartAt);

        var call = Assert.Single(harness.SlotCache.Calls);
        Assert.Equal(BookingId, call.BookingId);
        Assert.Equal(VisitDate, call.Date);
        Assert.Empty(harness.Api.SlotsCalls);
    }

    [Fact]
    public async Task LoadSlots_CachedStale_ShowsStaleWarningAndAllowsSubmission()
    {
        var harness = new Harness();
        harness.SlotCache.Reschedule = date => Task.FromResult(
            new SlotCacheResult(
                WorkingDay(date, SlotAt(date)),
                SlotCacheFreshness.CachedStale,
                Now.AddMinutes(-11)));

        await harness.ViewModel.LoadSlotsAsync();

        Assert.Equal(StaleWarning, harness.ViewModel.SlotsNotice);
        Assert.False(harness.ViewModel.IsSlotsUnavailable);
        Assert.True(harness.ViewModel.CanSelectSlots);

        harness.ViewModel.SelectSlotCommand.Execute(Assert.Single(harness.ViewModel.Slots));
        Assert.True(harness.ViewModel.CanSubmit);

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Single(await harness.Store.GetOperationsAsync(UserId));
    }

    [Fact]
    public async Task LoadSlots_Fresh_ShowsNoCacheWarning()
    {
        var harness = new Harness();

        await harness.ViewModel.LoadSlotsAsync();

        Assert.Null(harness.ViewModel.SlotsNotice);
        Assert.False(harness.ViewModel.HasSlotsNotice);
        Assert.False(harness.ViewModel.IsSlotsUnavailable);
        Assert.Single(harness.ViewModel.Slots);
    }

    [Fact]
    public async Task LoadSlots_Unavailable_ShowsStaleMessageAndBlocksSubmission()
    {
        var harness = new Harness();
        harness.SlotCache.Reschedule = _ => Task.FromResult(
            new SlotCacheResult(null, SlotCacheFreshness.Unavailable, null));

        var queued = 0;
        harness.ViewModel.RescheduleQueued += (_, _) => queued++;

        await harness.ViewModel.LoadSlotsAsync();

        Assert.Equal(StaleWarning, harness.ViewModel.SlotsError);
        Assert.True(harness.ViewModel.IsSlotsUnavailable);
        Assert.False(harness.ViewModel.CanSubmit);
        Assert.False(harness.ViewModel.CanSelectSlots);
        Assert.Empty(harness.ViewModel.Slots);
        Assert.Null(harness.ViewModel.SlotsNotice);

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Empty(await harness.Store.GetOperationsAsync(UserId));
        Assert.Empty(harness.Api.RescheduleCalls);
        Assert.Equal(0, queued);
    }

    [Fact]
    public async Task LoadSlots_WithoutSlotCache_UsesBookingsApi()
    {
        var harness = new Harness(withSlotCache: false);

        await harness.ViewModel.LoadSlotsAsync();

        var call = Assert.Single(harness.Api.SlotsCalls);
        Assert.Equal(VisitDate, call.Date);
        Assert.Single(harness.ViewModel.Slots);
        Assert.Empty(harness.SlotCache.Calls);
    }

    [Fact]
    public async Task ChangeDate_AfterStaleCache_ClearsSlotsNoticeOnFreshResponse()
    {
        var harness = new Harness();
        harness.SlotCache.Reschedule = date => Task.FromResult(
            new SlotCacheResult(
                WorkingDay(date, SlotAt(date)),
                date == VisitDate ? SlotCacheFreshness.CachedStale : SlotCacheFreshness.Fresh,
                date == VisitDate ? Now.AddMinutes(-11) : null));

        await harness.ViewModel.LoadSlotsAsync();
        Assert.Equal(StaleWarning, harness.ViewModel.SlotsNotice);

        await harness.ViewModel.ChangeDateAsync(NextDate.ToDateTime(TimeOnly.MinValue));

        Assert.Null(harness.ViewModel.SlotsNotice);
        Assert.False(harness.ViewModel.HasSlotsNotice);
        Assert.Equal(SlotAt(NextDate).StartAt, Assert.Single(harness.ViewModel.Slots).StartAt);
    }

    [Fact]
    public async Task SubmitAsync_Outbox_EnqueuesRescheduleWithExpectedVersion()
    {
        var harness = new Harness(updatedAt: Version);
        var queued = 0;
        var confirmed = 0;
        harness.ViewModel.RescheduleQueued += (_, _) => queued++;
        harness.ViewModel.Rescheduled += (_, _) => confirmed++;

        await harness.ViewModel.LoadSlotsAsync();
        var slot = Assert.Single(harness.ViewModel.Slots);
        harness.ViewModel.SelectSlotCommand.Execute(slot);

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        Assert.Equal(OutboxOperationKind.RescheduleBooking, operation.Kind);
        Assert.Equal(OutboxEntityKeys.Booking(BookingId), operation.EntityKey);
        Assert.Equal(OutboxOperationStatus.Pending, operation.Status);
        Assert.False(string.IsNullOrWhiteSpace(operation.IdempotencyKey));
        Assert.DoesNotContain(
            "idempotencyKey",
            operation.PayloadJson,
            StringComparison.OrdinalIgnoreCase);

        Assert.True(BookingSlotOverlay.TryReadRescheduleBooking(operation, out var payload));
        Assert.Equal(BookingId, payload.BookingId);
        Assert.Equal(VisitDate, payload.SlotDate);
        Assert.Equal(slot.StartAt, payload.StartAt);
        Assert.Equal(Version, payload.ExpectedUpdatedAt);

        Assert.Equal(1, queued);
        Assert.Equal(0, confirmed);
        Assert.Empty(harness.Api.RescheduleCalls);
        Assert.False(harness.ViewModel.IsSubmitting);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.True(harness.ViewModel.HasPendingReschedule);
        Assert.Equal(PendingText, harness.ViewModel.PendingRescheduleText);
        Assert.Null(harness.ViewModel.SelectedSlot);
        Assert.False(harness.ViewModel.CanSubmit);
        Assert.Contains(OutboxSyncTrigger.Enqueue, harness.Sync.Triggers);

        // Новое время не применяется к строке владельца: оно ещё не подтверждено сервером.
        Assert.Equal(VisitStartAt, harness.Item.StartAt);
        Assert.Equal(VisitEndAt, harness.Item.EndAt);
    }

    [Fact]
    public async Task SubmitAsync_OutboxOldSnapshot_SendsNullExpectedVersion()
    {
        var harness = new Harness(updatedAt: null);

        await harness.ViewModel.LoadSlotsAsync();
        harness.ViewModel.SelectSlotCommand.Execute(Assert.Single(harness.ViewModel.Slots));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        Assert.True(BookingSlotOverlay.TryReadRescheduleBooking(operation, out var payload));
        Assert.Null(payload.ExpectedUpdatedAt);
    }

    [Theory]
    [InlineData(OutboxOperationStatus.Pending)]
    [InlineData(OutboxOperationStatus.InFlight)]
    [InlineData(OutboxOperationStatus.Failed)]
    [InlineData(OutboxOperationStatus.Conflict)]
    public async Task SubmitAsync_UnresolvedReschedule_BlocksSecondSubmissionAndKeepsOperation(
        OutboxOperationStatus status)
    {
        var harness = new Harness();
        var enqueued = await harness.Outbox!.EnqueueAsync(
            OutboxOperations.RescheduleBooking(
                BookingId,
                VisitDate,
                SlotAt(VisitDate).StartAt,
                null));
        var operation = enqueued.Operation;
        Assert.NotNull(operation);
        var pending = operation!;

        switch (status)
        {
            case OutboxOperationStatus.Pending:
                break;

            case OutboxOperationStatus.InFlight:
                Assert.NotNull(await harness.Store.ClaimAsync(UserId, pending.Id, Now));
                break;

            case OutboxOperationStatus.Failed:
                Assert.NotNull(await harness.Store.MarkAsync(
                    UserId,
                    pending.Id,
                    OutboxOperationStatus.Failed,
                    404,
                    "booking.notFound",
                    ["booking.notFound"],
                    null,
                    Now));
                break;

            case OutboxOperationStatus.Conflict:
                Assert.NotNull(await harness.Store.ClaimAsync(UserId, pending.Id, Now));
                Assert.NotNull(await harness.Store.MarkConflictAsync(
                    UserId,
                    pending.Id,
                    new OutboxConflict(
                        "booking.update.concurrencyConflict",
                        "bookings",
                        BookingId,
                        Now,
                        false,
                        null),
                    409,
                    "booking.update.concurrencyConflict",
                    ["booking.update.concurrencyConflict"],
                    Now));
                break;
        }

        var before = Assert.Single(await harness.Store.GetOperationsAsync(UserId));

        await harness.ViewModel.LoadSlotsAsync();
        harness.ViewModel.SelectSlotCommand.Execute(Assert.Single(harness.ViewModel.Slots));
        Assert.NotNull(harness.ViewModel.SelectedSlot);

        await harness.ViewModel.RefreshPendingAsync();

        Assert.True(harness.ViewModel.HasPendingReschedule);
        Assert.Equal(PendingText, harness.ViewModel.PendingRescheduleText);
        Assert.Null(harness.ViewModel.SelectedSlot);
        Assert.False(harness.ViewModel.CanSubmit);
        Assert.False(harness.ViewModel.CanSelectSlots);

        // Выбор запрещён и после того, как экран узнал об операции.
        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);
        Assert.Null(harness.ViewModel.SelectedSlot);

        var queued = 0;
        harness.ViewModel.RescheduleQueued += (_, _) => queued++;

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        var after = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(before.IdempotencyKey, after.IdempotencyKey);
        Assert.Equal(before.PayloadJson, after.PayloadJson);
        Assert.Equal(status, after.Status);
        Assert.Equal(0, queued);
        Assert.Empty(harness.Api.RescheduleCalls);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedReschedule_AllowsSelectionAgain()
    {
        var harness = new Harness();
        var enqueued = await harness.Outbox!.EnqueueAsync(
            OutboxOperations.RescheduleBooking(
                BookingId,
                VisitDate,
                SlotAt(VisitDate).StartAt,
                null));
        var operation = enqueued.Operation;
        Assert.NotNull(operation);
        var pending = operation!;

        await harness.ViewModel.RefreshPendingAsync();
        Assert.True(harness.ViewModel.HasPendingReschedule);

        Assert.NotNull(await harness.Store.CompleteAsync(UserId, pending.Id));

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, pending));

        Assert.False(harness.ViewModel.HasPendingReschedule);
        Assert.Equal(string.Empty, harness.ViewModel.PendingRescheduleText);
        Assert.True(harness.ViewModel.CanSelectSlots);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_OtherBooking_DoesNotBlockCurrentBooking()
    {
        var harness = new Harness();
        var otherBookingId = Guid.NewGuid();
        var enqueued = await harness.Outbox!.EnqueueAsync(
            OutboxOperations.RescheduleBooking(
                otherBookingId,
                VisitDate,
                SlotAt(VisitDate).StartAt,
                null));
        var operation = enqueued.Operation;
        Assert.NotNull(operation);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Enqueued, operation!));

        Assert.False(harness.ViewModel.HasPendingReschedule);
        Assert.True(harness.ViewModel.CanSelectSlots);

        await harness.ViewModel.RefreshPendingAsync();

        Assert.False(harness.ViewModel.HasPendingReschedule);
    }

    [Fact]
    public async Task SubmitAsync_NoSession_ShowsSessionExpiredAndKeepsExistingOperation()
    {
        var harness = new Harness(withOwner: false);
        var seeded = await harness.Store.EnqueueAsync(
            UserId,
            OutboxOperations.RescheduleBooking(
                BookingId,
                VisitDate,
                SlotAt(VisitDate).StartAt,
                null) with
            {
                IdempotencyKey = "seed-key",
            },
            Now);

        var queued = 0;
        var confirmed = 0;
        harness.ViewModel.RescheduleQueued += (_, _) => queued++;
        harness.ViewModel.Rescheduled += (_, _) => confirmed++;

        await harness.ViewModel.LoadSlotsAsync();
        harness.ViewModel.SelectSlotCommand.Execute(Assert.Single(harness.ViewModel.Slots));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(SessionExpiredText, harness.ViewModel.ErrorMessage);
        Assert.NotNull(harness.ViewModel.SelectedSlot);
        Assert.Equal(0, queued);
        Assert.Equal(0, confirmed);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        Assert.Equal(seeded.Id, operation.Id);
        Assert.Equal(seeded.IdempotencyKey, operation.IdempotencyKey);
    }

    [Fact]
    public async Task SubmitAsync_StorageUnavailable_ShowsFailureWithoutClaimingSuccess()
    {
        var outbox = new StubOutbox(
            new OutboxEnqueueResult(OutboxOperationOutcome.StorageUnavailable, null));
        var harness = new Harness(outbox: outbox);
        var queued = 0;
        var confirmed = 0;
        harness.ViewModel.RescheduleQueued += (_, _) => queued++;
        harness.ViewModel.Rescheduled += (_, _) => confirmed++;

        await harness.ViewModel.LoadSlotsAsync();
        harness.ViewModel.SelectSlotCommand.Execute(Assert.Single(harness.ViewModel.Slots));

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(SubmitFailedText, harness.ViewModel.ErrorMessage);
        Assert.NotNull(harness.ViewModel.SelectedSlot);
        var request = Assert.Single(outbox.Requests);
        Assert.Equal(OutboxOperationKind.RescheduleBooking, request.Kind);
        // Ключ создаёт очередь, а не экран: запрос уходит без готового ключа.
        Assert.Null(request.IdempotencyKey);
        Assert.Equal(0, queued);
        Assert.Equal(0, confirmed);
        Assert.False(harness.ViewModel.HasPendingReschedule);
        Assert.Equal(0, outbox.RetryCalls);
        Assert.Equal(0, outbox.DeleteCalls);
        Assert.Equal(0, outbox.ClearCalls);
    }

    [Fact]
    public async Task SubmitAsync_WithoutOutbox_UsesDirectApiAndRaisesRescheduled()
    {
        var harness = new Harness(updatedAt: Version, withOutbox: false);
        var confirmed = 0;
        var queued = 0;
        harness.ViewModel.Rescheduled += (_, _) => confirmed++;
        harness.ViewModel.RescheduleQueued += (_, _) => queued++;

        await harness.ViewModel.LoadSlotsAsync();
        var slot = Assert.Single(harness.ViewModel.Slots);
        harness.ViewModel.SelectSlotCommand.Execute(slot);

        await harness.ViewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(1, confirmed);
        Assert.Equal(0, queued);
        Assert.Null(harness.ViewModel.ErrorMessage);

        var request = Assert.Single(harness.Api.RescheduleCalls);
        Assert.Equal(BookingId, request.BookingId);
        Assert.Equal(slot.StartAt, request.StartAt);
        Assert.Null(request.IdempotencyKey);
        Assert.Null(request.ExpectedUpdatedAt);
    }

    private static BookingListItem CreateItem(DateTimeOffset? updatedAt, DateTimeOffset now)
    {
        var booking = new BookingResponse(
            BookingId,
            UserId,
            BarberProfileId,
            BarberServiceId,
            SalonId,
            VisitStartAt,
            VisitEndAt,
            2400m,
            BookingStatus.Confirmed,
            "idempotency-key-1",
            null,
            null,
            null,
            now,
            false,
            UpdatedAt: updatedAt ?? default);

        return new BookingListItem(booking, now);
    }

    private static BarberSlotsResponse WorkingDay(
        DateOnly date,
        params BarberSlotResponse[] slots) =>
        new(
            BarberProfileId,
            SalonId,
            BarberServiceId,
            HairServiceId,
            date,
            "Europe/Moscow",
            new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(3)),
            new DateTimeOffset(date.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(3)),
            45,
            true,
            slots);

    /// <summary>
    /// Слот «18:30–19:15» в поясе салона: в UTC это 15:30–16:15.
    /// </summary>
    private static BarberSlotResponse SlotAt(DateOnly date) => new(
        new DateTimeOffset(date.ToDateTime(new TimeOnly(15, 30)), TimeSpan.Zero),
        new DateTimeOffset(date.ToDateTime(new TimeOnly(16, 15)), TimeSpan.Zero));

    /// <summary>
    /// Подменённый клиент записей: фиксирует прямое чтение сетки и прямой перенос.
    /// </summary>
    private sealed class FakeBookingsApi : IBookingsApi
    {
        public List<SlotsRequest> SlotsCalls { get; } = [];

        public List<RescheduleRequest> RescheduleCalls { get; } = [];

        public Task<BarberSlotsResponse> GetRescheduleSlotsAsync(
            Guid bookingId,
            DateOnly slotDate,
            CancellationToken cancellationToken = default)
        {
            SlotsCalls.Add(new SlotsRequest(bookingId, slotDate));

            return Task.FromResult(WorkingDay(slotDate, SlotAt(slotDate)));
        }

        public Task RescheduleBookingAsync(
            Guid bookingId,
            DateTimeOffset startAt,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null,
            DateTimeOffset? expectedUpdatedAt = null)
        {
            RescheduleCalls.Add(new RescheduleRequest(
                bookingId,
                startAt,
                idempotencyKey,
                expectedUpdatedAt));

            return Task.CompletedTask;
        }

        public Task<Guid> CreateBookingAsync(
            CreateBookingRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран переноса не создаёт записи.");

        public Task<PagedResponse<BookingResponse>> GetBookingsAsync(
            BookingScope scope,
            Guid userId,
            string? cursor = null,
            int pageSize = 20,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран переноса не читает список записей.");

        public Task CancelBookingAsync(
            Guid bookingId,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null) =>
            throw new NotSupportedException("Экран переноса не отменяет записи.");
    }

    /// <summary>
    /// Подменённый кэш слотов переноса: отдаёт заданную свежесть и запоминает запрос.
    /// </summary>
    private sealed class FakeSlotCache : ISlotCache
    {
        public List<SlotRequest> Calls { get; } = [];

        public Func<DateOnly, Task<SlotCacheResult>> Reschedule { get; set; } =
            date => Task.FromResult(
                new SlotCacheResult(
                    WorkingDay(date, SlotAt(date)),
                    SlotCacheFreshness.Fresh,
                    null));

        public Task<SlotCacheResult> GetBarberSlotsAsync(
            Guid barberProfileId,
            DateOnly slotDate,
            Guid? hairServiceId,
            Guid salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран переноса не читает слоты создания.");

        public Task<SlotCacheResult> GetRescheduleSlotsAsync(
            Guid bookingId,
            DateOnly slotDate,
            CancellationToken cancellationToken = default)
        {
            Calls.Add(new SlotRequest(bookingId, slotDate));

            return Reschedule(slotDate);
        }

        public Task InvalidateBarberDayAsync(
            Guid barberProfileId,
            Guid salonId,
            Guid? hairServiceId,
            DateOnly slotDate,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task InvalidateRescheduleAsync(
            Guid bookingId,
            DateOnly slotDate,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    /// <summary>
    /// Подменённая очередь для сценариев отказа: ничего не хранит и считает опасные вызовы.
    /// </summary>
    private sealed class StubOutbox(OutboxEnqueueResult enqueueResult) : IOutbox
    {
        public List<OutboxEnqueueRequest> Requests { get; } = [];

        public IReadOnlyList<OutboxOperation> Operations { get; set; } = [];

        public int RetryCalls { get; private set; }

        public int DeleteCalls { get; private set; }

        public int ClearCalls { get; private set; }

        public Task<OutboxEnqueueResult> EnqueueAsync(
            OutboxEnqueueRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);

            return Task.FromResult(enqueueResult);
        }

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Operations);

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            OutboxOperationKind kind,
            string? entityKey = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OutboxOperation>>(
                Operations
                    .Where(operation => operation.Kind == kind)
                    .Where(operation => entityKey is null || operation.EntityKey == entityKey)
                    .ToList());

        public Task<bool> RetryAsync(
            Guid operationId,
            CancellationToken cancellationToken = default)
        {
            RetryCalls++;

            return Task.FromResult(false);
        }

        public Task<bool> DeleteAsync(
            Guid operationId,
            CancellationToken cancellationToken = default)
        {
            DeleteCalls++;

            return Task.FromResult(false);
        }

        public Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default)
        {
            ClearCalls++;

            return Task.FromResult(0);
        }

        public Task<int> CountUnsentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }

    /// <summary>
    /// Параметры запроса сетки переноса.
    /// </summary>
    private sealed record SlotRequest(Guid BookingId, DateOnly Date);

    private sealed record SlotsRequest(Guid BookingId, DateOnly Date);

    /// <summary>
    /// Параметры прямого переноса: ровно тот инстант, который выбрал человек.
    /// </summary>
    private sealed record RescheduleRequest(
        Guid BookingId,
        DateTimeOffset StartAt,
        string? IdempotencyKey,
        DateTimeOffset? ExpectedUpdatedAt);

    /// <summary>
    /// Владелец очереди: заданный пользователь либо отсутствие сессии.
    /// </summary>
    private sealed class FixedOwnerProvider(Guid? owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(owner);
    }

    /// <summary>
    /// Движок отправки для экрана: только записывает запросы синхронизации.
    /// </summary>
    private sealed class RecordingSync : IOutboxSync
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
        public DateTimeOffset Now { get; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// Собранный экран: настоящая очередь, подменённые часы, API и кэш слотов.
    /// </summary>
    private sealed class Harness
    {
        public Harness(
            DateTimeOffset? updatedAt = null,
            bool withSlotCache = true,
            bool withOutbox = true,
            IOutbox? outbox = null,
            bool withOwner = true)
        {
            Clock = new FixedTimeProvider(Now);
            Item = CreateItem(updatedAt, Clock.Now);
            OwnerProvider = new FixedOwnerProvider(withOwner ? UserId : null);

            var resolvedOutbox = outbox ?? (withOutbox
                ? new OutboxService(Store, OwnerProvider, Events, Sync, Clock)
                : null);
            Outbox = resolvedOutbox;

            ViewModel = new RescheduleBookingViewModel(
                Api,
                Clock,
                autoRetry: null,
                slotCache: withSlotCache ? SlotCache : null,
                outbox: resolvedOutbox);
            ViewModel.Initialize(Item);
        }

        public FakeBookingsApi Api { get; } = new();

        public FakeSlotCache SlotCache { get; } = new();

        public FixedTimeProvider Clock { get; }

        public BookingListItem Item { get; }

        public InMemoryOutboxStore Store { get; } = new();

        public OutboxEvents Events { get; } = new();

        public RecordingSync Sync { get; } = new();

        public FixedOwnerProvider OwnerProvider { get; }

        public IOutbox? Outbox { get; }

        public RescheduleBookingViewModel ViewModel { get; }
    }
}
