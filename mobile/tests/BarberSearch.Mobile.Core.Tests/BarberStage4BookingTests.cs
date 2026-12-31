using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Bookings.CreateBooking;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.HairServices.GetHairServices;
using BarberSearch.Contracts.Reviews.GetReviews;
using BarberSearch.Contracts.Specializations.GetSpecializations;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.HairServices;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Bookings;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Media;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Этап 4 для карточки мастера: слот-кэш, офлайн-постановка брони, наложение очереди
/// и предзагрузка медиа.
/// </summary>
/// <remarks>
/// Очередь настоящая — <see cref="OutboxService"/> поверх <see cref="InMemoryOutboxStore"/>:
/// так проверяются сгенерированный ключ идемпотентности, payload и реальные переходы статусов.
/// События доставляет тест: страницы в Core-тестах нет, а именно она в приложении переводит
/// их на UI-поток.
/// </remarks>
public sealed class BarberStage4BookingTests
{
    private static readonly string[] ExpectedPrefetchUrls =
    [
        "http://localhost:5243/api/media/portfolio/thumb-1.webp",
        "http://localhost:5243/api/media/portfolio/thumb-2.webp",
        "http://localhost:5243/api/media/portfolio/thumb-3.webp",
        "http://localhost:5243/api/media/portfolio/thumb-4.webp",
    ];

    private static readonly Guid UserId = Guid.Parse("9f800000-0000-4000-8000-000000000001");
    private static readonly Guid ProfileId = Guid.Parse("9f800000-0000-4000-8000-000000000002");
    private static readonly Guid MoscowSalonId = Guid.Parse("9f800000-0000-4000-8000-000000000003");
    private static readonly Guid HairServiceId = Guid.Parse("9f800000-0000-4000-8000-000000000004");
    private static readonly Guid BarberServiceId = Guid.Parse("9f800000-0000-4000-8000-000000000005");
    private static readonly Guid CreatedId = Guid.Parse("9f800000-0000-4000-8000-000000000006");
    private static readonly Guid ServiceSpecializationId = Guid.Parse("9f800000-0000-4000-8000-000000000007");

    private static readonly DateTimeOffset Now = new(2026, 11, 14, 22, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly SalonToday = new(2026, 11, 15);

    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string PendingText = "Ожидает подтверждения";
    private const string WaitingBookingText = "Запись ожидает подтверждения";
    private const string CachedFreshText = "Свободное время из кэша — оно может быть уже занято.";
    private const string CachedStaleText = "Свободное время устарело. Подключитесь к сети.";
    private const string ConflictText = "Нужно решить";
    private const string FailedText = "Не отправлено";

    [Fact]
    public async Task InitializeAsync_SlotCacheFresh_UsesCacheAndShowsSlots()
    {
        using var harness = new Harness();

        await harness.ViewModel.InitializeAsync(ProfileId);

        var call = Assert.Single(harness.SlotCache.Calls);

        Assert.Equal(ProfileId, call.BarberProfileId);
        Assert.Equal(SalonToday, call.Date);
        Assert.Null(call.HairServiceId);
        Assert.Equal(MoscowSalonId, call.SalonId);
        Assert.Empty(harness.Api.SlotsCalls);
        Assert.Single(harness.ViewModel.Slots);
        Assert.False(harness.ViewModel.HasSlotsCacheNotice);
        Assert.Equal(string.Empty, harness.ViewModel.SlotsCacheNoticeText);
        Assert.False(harness.ViewModel.IsSlotsUnavailable);
        Assert.Null(harness.ViewModel.SlotsErrorText);
    }

    [Fact]
    public async Task SelectServiceAsync_SlotCacheFresh_RequestsSelectedServiceAndHidesCacheNotice()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync(ProfileId);

        harness.SlotCache.BarberSlots = (profileId, date, hairServiceId, salonId) =>
            Task.FromResult(new SlotCacheResult(
                WorkingDay(date, hairServiceId is null ? null : BarberServiceId, hairServiceId, salonId, SlotAt(date)),
                SlotCacheFreshness.Fresh,
                null));

        await harness.ViewModel.SelectServiceAsync(harness.ViewModel.ServiceOptions[1]);

        var call = harness.SlotCache.Calls[^1];

        Assert.Equal(HairServiceId, call.HairServiceId);
        Assert.False(harness.ViewModel.HasSlotsCacheNotice);
        Assert.True(harness.ViewModel.CanSelectSlots);

        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);

        Assert.False(harness.ViewModel.IsPriceProvisional);
        Assert.True(harness.ViewModel.IsPriceFinal);
    }

    [Fact]
    public async Task SelectServiceAsync_SlotCacheCachedFresh_ShowsCacheNoticeAndProvisionalPrice()
    {
        using var harness = new Harness();

        harness.SlotCache.BarberSlots = (profileId, date, hairServiceId, salonId) =>
            Task.FromResult(new SlotCacheResult(
                WorkingDay(date, hairServiceId is null ? null : BarberServiceId, hairServiceId, salonId, SlotAt(date)),
                SlotCacheFreshness.CachedFresh,
                Now));

        await harness.ViewModel.InitializeAsync(ProfileId);
        await harness.ViewModel.SelectServiceAsync(harness.ViewModel.ServiceOptions[1]);

        Assert.True(harness.ViewModel.HasSlotsCacheNotice);
        Assert.Equal(CachedFreshText, harness.ViewModel.SlotsCacheNoticeText);
        Assert.True(harness.ViewModel.CanSelectSlots);

        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);

        Assert.True(harness.ViewModel.IsPriceProvisional);
        Assert.StartsWith("Предварительная цена: ", harness.ViewModel.ProvisionalPriceText, StringComparison.Ordinal);
        Assert.False(harness.ViewModel.IsPriceFinal);
    }

    [Fact]
    public async Task SelectServiceAsync_SlotCacheCachedStale_ShowsStaleNotice()
    {
        using var harness = new Harness();

        harness.SlotCache.BarberSlots = (profileId, date, hairServiceId, salonId) =>
            Task.FromResult(new SlotCacheResult(
                WorkingDay(date, hairServiceId is null ? null : BarberServiceId, hairServiceId, salonId, SlotAt(date)),
                SlotCacheFreshness.CachedStale,
                Now.AddHours(-3)));

        await harness.ViewModel.InitializeAsync(ProfileId);
        await harness.ViewModel.SelectServiceAsync(harness.ViewModel.ServiceOptions[1]);

        Assert.True(harness.ViewModel.HasSlotsCacheNotice);
        Assert.Equal(CachedStaleText, harness.ViewModel.SlotsCacheNoticeText);
        Assert.True(harness.ViewModel.CanSelectSlots);
    }

    [Fact]
    public async Task InitializeAsync_SlotCacheUnavailable_ShowsUnavailableStateAndDisallowsBooking()
    {
        using var harness = new Harness();

        harness.SlotCache.BarberSlots = (_, _, _, _) =>
            Task.FromResult(new SlotCacheResult(null, SlotCacheFreshness.Unavailable, null));

        await harness.ViewModel.InitializeAsync(ProfileId);

        Assert.True(harness.ViewModel.IsSlotsUnavailable);
        Assert.Equal(NetworkText, harness.ViewModel.SlotsErrorText);
        Assert.Empty(harness.ViewModel.Slots);
        Assert.False(harness.ViewModel.CanSelectSlots);
        Assert.False(harness.ViewModel.IsBookingPanelVisible);
        Assert.False(harness.ViewModel.IsPriceProvisional);
        Assert.Empty(harness.Bookings.Requests);
    }

    [Fact]
    public async Task InitializeAsync_WithoutSlotCache_UsesBarberApiSlots()
    {
        using var harness = new Harness(withSlotCache: false);

        await harness.ViewModel.InitializeAsync(ProfileId);

        var call = Assert.Single(harness.Api.SlotsCalls);

        Assert.Equal(SalonToday, call.Date);
        Assert.Null(call.HairServiceId);
        Assert.Equal(MoscowSalonId, call.SalonId);
        Assert.Single(harness.ViewModel.Slots);
        Assert.False(harness.ViewModel.HasSlotsCacheNotice);
    }

    [Fact]
    public async Task SelectServiceAsync_PendingCreateBooking_HidesMatchingSlotAndShowsHint()
    {
        using var harness = new Harness();
        var pending = SlotAt(SalonToday);
        var other = SlotAt(SalonToday, 19, 0, 45);

        harness.SlotCache.BarberSlots = (profileId, date, hairServiceId, salonId) =>
            Task.FromResult(new SlotCacheResult(
                WorkingDay(
                    date,
                    hairServiceId is null ? null : BarberServiceId,
                    hairServiceId,
                    salonId,
                    pending,
                    other),
                SlotCacheFreshness.Fresh,
                null));

        await harness.Service.EnqueueAsync(
            OutboxOperations.CreateBooking(
                ProfileId,
                BarberServiceId,
                HairServiceId,
                MoscowSalonId,
                SalonToday,
                pending.StartAt,
                null,
                2400m,
                "Тимур Мастеров",
                "E2E Стрижка",
                "E2E Studio",
                "Europe/Moscow"));

        await harness.ViewModel.InitializeAsync(ProfileId);
        await harness.ViewModel.SelectServiceAsync(harness.ViewModel.ServiceOptions[1]);

        var slot = Assert.Single(harness.ViewModel.Slots);

        Assert.Equal(other.StartAt, slot.StartAt);
        Assert.True(harness.ViewModel.HasPendingSlotOverlay);
        Assert.Equal(WaitingBookingText, harness.ViewModel.PendingSlotOverlayText);
        Assert.DoesNotContain(harness.ViewModel.Slots, option => option.StartAt == pending.StartAt);
    }

    [Fact]
    public async Task BookAsync_WithOutbox_EnqueuesCreateBookingWithExpectedPriceAndSnapshot()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync(ProfileId);
        await SelectServiceAndSlotAsync(harness.ViewModel);
        harness.ViewModel.CustomerNote = "  Покороче сзади  ";

        var slot = harness.ViewModel.Slots[0];

        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        Assert.Empty(harness.Bookings.Requests);

        var request = Assert.Single(harness.Outbox.Enqueued);

        Assert.Null(request.IdempotencyKey);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));

        Assert.Equal(OutboxOperationKind.CreateBooking, operation.Kind);
        Assert.False(string.IsNullOrWhiteSpace(operation.IdempotencyKey));
        Assert.True(BookingSlotOverlay.TryReadCreateBooking(operation, out var payload));
        Assert.Equal(ProfileId, payload.BarberProfileId);
        Assert.Equal(BarberServiceId, payload.BarberServiceId);
        Assert.Equal(HairServiceId, payload.HairServiceId);
        Assert.Equal(MoscowSalonId, payload.SalonId);
        Assert.Equal(SalonToday, payload.SlotDate);
        Assert.Equal(slot.StartAt, payload.StartAt);
        Assert.Equal("Покороче сзади", payload.CustomerNote);
        Assert.Equal(2400m, payload.ExpectedPrice);
        Assert.Equal("Тимур Мастеров", payload.BarberName);
        Assert.Equal("E2E Стрижка", payload.ServiceName);
        Assert.Equal("E2E Studio", payload.SalonName);
        Assert.Equal("Europe/Moscow", payload.SalonTimeZoneId);
    }

    [Fact]
    public async Task BookAsync_WithOutbox_PendingDoesNotShowBookedOrConfirmed()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync(ProfileId);
        await SelectServiceAndSlotAsync(harness.ViewModel);

        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.IsBooked);
        Assert.False(harness.ViewModel.IsOutboxConfirmed);
        Assert.False(harness.ViewModel.IsSuccessVisible);
        Assert.True(harness.ViewModel.IsAwaitingConfirmation);
        Assert.True(harness.ViewModel.HasActiveBookingOperation);
        Assert.Equal(PendingText, harness.ViewModel.PendingBookingStatusText);
        Assert.False(harness.ViewModel.IsBookFormVisible);
        Assert.True(harness.ViewModel.IsPriceProvisional);
        Assert.True(harness.ViewModel.HasPendingSlotOverlay);
        Assert.Empty(harness.ViewModel.Slots);
        Assert.Null(harness.ViewModel.BookingErrorText);
    }

    [Fact]
    public async Task BookAsync_WithOutbox_RepeatedCommand_EnqueuesOnce()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync(ProfileId);
        await SelectServiceAndSlotAsync(harness.ViewModel);

        await harness.ViewModel.BookCommand.ExecuteAsync(null);
        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        Assert.Single(harness.Outbox.Enqueued);
        Assert.Single(await harness.Store.GetOperationsAsync(UserId));
    }

    [Fact]
    public async Task BookAsync_WithOutbox_ExistingMatchingOperation_DoesNotEnqueueSecond()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync(ProfileId);
        await SelectServiceAndSlotAsync(harness.ViewModel);

        var slot = harness.ViewModel.Slots[0];

        await harness.Service.EnqueueAsync(
            OutboxOperations.CreateBooking(
                ProfileId,
                BarberServiceId,
                HairServiceId,
                MoscowSalonId,
                SalonToday,
                slot.StartAt,
                null,
                2400m,
                "Тимур Мастеров",
                "E2E Стрижка",
                "E2E Studio",
                "Europe/Moscow"));

        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        Assert.Empty(harness.Outbox.Enqueued);
        Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        Assert.True(harness.ViewModel.IsAwaitingConfirmation);
        Assert.False(harness.ViewModel.IsBooked);
    }

    [Fact]
    public async Task BookAsync_WithOutbox_CompletedEvent_ShowsConfirmationAndReloadsSlots()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync(ProfileId);
        await SelectServiceAndSlotAsync(harness.ViewModel);

        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var callsBefore = harness.SlotCache.Calls.Count;

        harness.SlotCache.BarberSlots = (profileId, date, hairServiceId, salonId) =>
            Task.FromResult(new SlotCacheResult(
                WorkingDay(date, hairServiceId is null ? null : BarberServiceId, hairServiceId, salonId),
                SlotCacheFreshness.Fresh,
                null));

        var completed = await harness.Store.CompleteAsync(UserId, operation.Id);

        Assert.NotNull(completed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, completed!));

        Assert.True(harness.ViewModel.IsOutboxConfirmed);
        Assert.True(harness.ViewModel.IsSuccessVisible);
        Assert.False(harness.ViewModel.IsBooked);
        Assert.False(harness.ViewModel.IsAwaitingConfirmation);
        Assert.False(harness.ViewModel.HasActiveBookingOperation);
        Assert.Equal(string.Empty, harness.ViewModel.PendingBookingStatusText);
        Assert.False(harness.ViewModel.IsPriceProvisional);
        Assert.Equal(callsBefore + 1, harness.SlotCache.Calls.Count);
        Assert.Empty(harness.ViewModel.Slots);
    }

    [Fact]
    public async Task BookAsync_WithOutbox_CompletedDuringEnqueue_ShowsConfirmationAndReloadsSlots()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync(ProfileId);
        await SelectServiceAndSlotAsync(harness.ViewModel);

        OutboxOperation? completed = null;

        harness.SlotCache.BarberSlots = (profileId, date, hairServiceId, salonId) =>
            Task.FromResult(new SlotCacheResult(
                WorkingDay(date, hairServiceId is null ? null : BarberServiceId, hairServiceId, salonId),
                SlotCacheFreshness.Fresh,
                null));

        // OutboxOperationStatus не содержит Completed: подтверждение — это событие очереди.
        // Проверяем гонку, когда событие приходит ещё до возврата постановки.
        harness.Outbox.AfterEnqueue = async operation =>
        {
            completed = await harness.Store.CompleteAsync(UserId, operation.Id);

            if (completed is not null)
            {
                await harness.ViewModel.OnOutboxChangedAsync(
                    new OutboxChangedEventArgs(OutboxChangeKind.Completed, completed));
            }
        };

        var callsBefore = harness.SlotCache.Calls.Count;

        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        Assert.NotNull(completed);
        Assert.True(harness.ViewModel.IsOutboxConfirmed);
        Assert.True(harness.ViewModel.IsSuccessVisible);
        Assert.False(harness.ViewModel.IsBooked);
        Assert.False(harness.ViewModel.HasActiveBookingOperation);
        Assert.Empty(await harness.Store.GetOperationsAsync(UserId));
        Assert.Equal(callsBefore + 1, harness.SlotCache.Calls.Count);
        Assert.Empty(harness.ViewModel.Slots);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_BookingsDeltaAfterCompletion_ReloadsSlots()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync(ProfileId);
        await SelectServiceAndSlotAsync(harness.ViewModel);
        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var callsBefore = harness.SlotCache.Calls.Count;

        // Событие Completed экран не получил: операцию убрала синхронизация, а delta
        // остаётся единственным сигналом, что сетку пора перечитать.
        await harness.Store.CompleteAsync(UserId, operation.Id);

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings);

        Assert.False(harness.ViewModel.HasActiveBookingOperation);
        Assert.False(harness.ViewModel.IsBooked);
        Assert.False(harness.ViewModel.IsOutboxConfirmed);
        Assert.Equal(callsBefore + 1, harness.SlotCache.Calls.Count);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_Conflict_ShowsDecisionStateAndOperationId()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync(ProfileId);
        await SelectServiceAndSlotAsync(harness.ViewModel);
        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var conflict = await harness.Store.MarkAsync(
            UserId,
            operation.Id,
            OutboxOperationStatus.Conflict,
            409,
            "booking.add.overlap",
            ["booking.add.overlap"],
            null,
            Now);

        Assert.NotNull(conflict);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Conflict, conflict!));

        Assert.True(harness.ViewModel.IsBookingConflict);
        Assert.False(harness.ViewModel.IsAwaitingConfirmation);
        Assert.False(harness.ViewModel.IsBookingFailed);
        Assert.Equal(ConflictText, harness.ViewModel.PendingBookingStatusText);
        Assert.Equal(operation.Id, harness.ViewModel.ConflictOperationId);
        Assert.Equal("Слот уже занят. Выберите другое время.", harness.ViewModel.BookingErrorText);
        Assert.False(harness.ViewModel.IsBooked);
        Assert.False(harness.ViewModel.IsOutboxConfirmed);
        Assert.True(harness.ViewModel.HasPendingSlotOverlay);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_Failed_ShowsErrorAndKeepsSlotHidden()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync(ProfileId);
        await SelectServiceAndSlotAsync(harness.ViewModel);
        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var failed = await harness.Store.MarkAsync(
            UserId,
            operation.Id,
            OutboxOperationStatus.Failed,
            400,
            "booking.create.idempotencyKeyConflict",
            ["booking.create.idempotencyKeyConflict"],
            null,
            Now);

        Assert.NotNull(failed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        Assert.True(harness.ViewModel.IsBookingFailed);
        Assert.False(harness.ViewModel.IsAwaitingConfirmation);
        Assert.Equal(FailedText, harness.ViewModel.PendingBookingStatusText);
        Assert.Equal("Не удалось создать запись.", harness.ViewModel.BookingErrorText);
        Assert.False(harness.ViewModel.IsBooked);
        Assert.False(harness.ViewModel.IsOutboxConfirmed);
        Assert.True(harness.ViewModel.HasActiveBookingOperation);
        Assert.True(harness.ViewModel.HasPendingSlotOverlay);
        Assert.Equal(
            OutboxOperationStatus.Failed,
            Assert.Single(await harness.Store.GetOperationsAsync(UserId)).Status);
    }

    [Fact]
    public async Task RetryBookingOperationCommand_FailedOperation_ReturnsToPending()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync(ProfileId);
        await SelectServiceAndSlotAsync(harness.ViewModel);
        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var failed = await harness.Store.MarkAsync(
            UserId,
            operation.Id,
            OutboxOperationStatus.Failed,
            400,
            "booking.create.idempotencyKeyConflict",
            ["booking.create.idempotencyKeyConflict"],
            null,
            Now);

        Assert.NotNull(failed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        await harness.ViewModel.RetryBookingOperationCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.IsAwaitingConfirmation);
        Assert.False(harness.ViewModel.IsBookingFailed);
        Assert.Null(harness.ViewModel.BookingErrorText);
        var retried = Assert.Single(await harness.Store.GetOperationsAsync(UserId));

        Assert.Equal(operation.Id, retried.Id);
        Assert.Equal(OutboxOperationStatus.Pending, retried.Status);
    }

    [Fact]
    public async Task DeleteBookingOperationCommand_FailedOperation_RemovesOperationAndReloadsSlots()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync(ProfileId);
        await SelectServiceAndSlotAsync(harness.ViewModel);
        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var failed = await harness.Store.MarkAsync(
            UserId,
            operation.Id,
            OutboxOperationStatus.Failed,
            400,
            "booking.create.idempotencyKeyConflict",
            ["booking.create.idempotencyKeyConflict"],
            null,
            Now);

        Assert.NotNull(failed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        var callsBefore = harness.SlotCache.Calls.Count;

        await harness.ViewModel.DeleteBookingOperationCommand.ExecuteAsync(null);

        Assert.Empty(await harness.Store.GetOperationsAsync(UserId));
        Assert.False(harness.ViewModel.HasActiveBookingOperation);
        Assert.False(harness.ViewModel.HasPendingSlotOverlay);
        Assert.Equal(callsBefore + 1, harness.SlotCache.Calls.Count);
        Assert.NotEmpty(harness.ViewModel.Slots);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_Deleted_ReloadsSlotsAndClearsPendingState()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync(ProfileId);
        await SelectServiceAndSlotAsync(harness.ViewModel);
        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var callsBefore = harness.SlotCache.Calls.Count;
        var deleted = await harness.Store.DeleteAsync(UserId, operation.Id);

        Assert.NotNull(deleted);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Deleted, deleted!));

        Assert.False(harness.ViewModel.HasActiveBookingOperation);
        Assert.False(harness.ViewModel.IsOutboxConfirmed);
        Assert.False(harness.ViewModel.IsBooked);
        Assert.Equal(callsBefore + 1, harness.SlotCache.Calls.Count);
        Assert.True(harness.ViewModel.CanSelectSlots);
        Assert.NotEmpty(harness.ViewModel.Slots);
        Assert.False(harness.ViewModel.HasPendingSlotOverlay);
    }

    [Fact]
    public async Task ChangeTimeAsync_WithPendingOperation_KeepsOperationInOutbox()
    {
        using var harness = new Harness();
        await harness.ViewModel.InitializeAsync(ProfileId);
        await SelectServiceAndSlotAsync(harness.ViewModel);
        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        Assert.Single(await harness.Store.GetOperationsAsync(UserId));

        await harness.ViewModel.ChangeTimeCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.IsSummaryVisible);
        Assert.True(harness.ViewModel.HasActiveBookingOperation);
        Assert.True(harness.ViewModel.IsAwaitingConfirmation);
        Assert.Equal(PendingText, harness.ViewModel.PendingBookingStatusText);
        Assert.True(harness.ViewModel.IsBookingPanelVisible);
        Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        Assert.True(harness.ViewModel.HasPendingSlotOverlay);
    }

    [Fact]
    public async Task BookAsync_AfterChangeTimeWhilePending_DoesNotEnqueueSecond()
    {
        using var harness = new Harness();
        harness.SlotCache.BarberSlots = (_, date, hairServiceId, salonId) =>
            Task.FromResult(TwoSlotResult(date, hairServiceId, salonId));
        await harness.ViewModel.InitializeAsync(ProfileId);
        await harness.ViewModel.SelectServiceAsync(harness.ViewModel.ServiceOptions[1]);
        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);
        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));

        await harness.ViewModel.ChangeTimeCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.HasActiveBookingOperation);
        var other = Assert.Single(harness.ViewModel.Slots);

        harness.ViewModel.SelectSlotCommand.Execute(other);

        Assert.True(harness.ViewModel.IsSummaryVisible);
        Assert.True(harness.ViewModel.HasActiveBookingOperation);
        Assert.False(harness.ViewModel.IsBookFormVisible);

        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        Assert.Single(harness.Outbox.Enqueued);
        Assert.Equal(operation.Id, Assert.Single(await harness.Store.GetOperationsAsync(UserId)).Id);
        Assert.False(harness.ViewModel.IsBooked);
        Assert.False(harness.ViewModel.IsOutboxConfirmed);
        Assert.True(harness.ViewModel.IsAwaitingConfirmation);
    }

    [Fact]
    public async Task BookAsync_WithPendingCreateOnDifferentSlot_DoesNotEnqueueSecond()
    {
        using var harness = new Harness();
        harness.SlotCache.BarberSlots = (_, date, hairServiceId, salonId) =>
            Task.FromResult(TwoSlotResult(date, hairServiceId, salonId));
        await harness.ViewModel.InitializeAsync(ProfileId);
        await harness.ViewModel.SelectServiceAsync(harness.ViewModel.ServiceOptions[1]);
        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);

        var other = harness.ViewModel.Slots[1];

        await harness.Service.EnqueueAsync(
            OutboxOperations.CreateBooking(
                ProfileId,
                BarberServiceId,
                HairServiceId,
                MoscowSalonId,
                SalonToday,
                other.StartAt,
                null,
                2400m,
                "Тимур Мастеров",
                "E2E Стрижка",
                "E2E Studio",
                "Europe/Moscow"));

        var existing = Assert.Single(await harness.Store.GetOperationsAsync(UserId));

        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        Assert.Empty(harness.Outbox.Enqueued);
        Assert.Equal(existing.Id, Assert.Single(await harness.Store.GetOperationsAsync(UserId)).Id);
        Assert.True(harness.ViewModel.IsSummaryVisible);
        Assert.True(harness.ViewModel.IsAwaitingConfirmation);
        Assert.True(harness.ViewModel.HasActiveBookingOperation);
        Assert.False(harness.ViewModel.IsBookFormVisible);
        Assert.False(harness.ViewModel.IsBooked);
    }

    [Fact]
    public async Task BookAsync_AfterCompleted_AllowsNewBooking()
    {
        using var harness = new Harness();
        harness.SlotCache.BarberSlots = (_, date, hairServiceId, salonId) =>
            Task.FromResult(TwoSlotResult(date, hairServiceId, salonId));
        await harness.ViewModel.InitializeAsync(ProfileId);
        await harness.ViewModel.SelectServiceAsync(harness.ViewModel.ServiceOptions[1]);
        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);
        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var completed = await harness.Store.CompleteAsync(UserId, operation.Id);

        Assert.NotNull(completed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, completed!));

        Assert.True(harness.ViewModel.IsOutboxConfirmed);
        Assert.False(harness.ViewModel.HasActiveBookingOperation);

        harness.ViewModel.BookAgainCommand.Execute(null);

        Assert.False(harness.ViewModel.IsOutboxConfirmed);
        Assert.NotEmpty(harness.ViewModel.Slots);

        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);
        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.Outbox.Enqueued.Count);
        Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        Assert.True(harness.ViewModel.IsAwaitingConfirmation);
        Assert.False(harness.ViewModel.IsBooked);
    }

    [Fact]
    public async Task BookAsync_AfterChangeTimeThenCompleted_AllowsNewBooking()
    {
        using var harness = new Harness();
        harness.SlotCache.BarberSlots = (_, date, hairServiceId, salonId) =>
            Task.FromResult(TwoSlotResult(date, hairServiceId, salonId));
        await harness.ViewModel.InitializeAsync(ProfileId);
        await harness.ViewModel.SelectServiceAsync(harness.ViewModel.ServiceOptions[1]);
        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);
        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        await harness.ViewModel.ChangeTimeCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.HasActiveBookingOperation);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var completed = await harness.Store.CompleteAsync(UserId, operation.Id);

        Assert.NotNull(completed);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, completed!));

        Assert.False(harness.ViewModel.HasActiveBookingOperation);
        Assert.False(harness.ViewModel.IsOutboxConfirmed);
        Assert.NotEmpty(harness.ViewModel.Slots);

        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);
        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.Outbox.Enqueued.Count);
        Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        Assert.True(harness.ViewModel.IsAwaitingConfirmation);
        Assert.False(harness.ViewModel.IsBooked);
    }

    [Fact]
    public async Task BookAsync_AfterDeleted_AllowsNewBooking()
    {
        using var harness = new Harness();
        harness.SlotCache.BarberSlots = (_, date, hairServiceId, salonId) =>
            Task.FromResult(TwoSlotResult(date, hairServiceId, salonId));
        await harness.ViewModel.InitializeAsync(ProfileId);
        await harness.ViewModel.SelectServiceAsync(harness.ViewModel.ServiceOptions[1]);
        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);
        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        await harness.ViewModel.ChangeTimeCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.HasActiveBookingOperation);

        var operation = Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        var deleted = await harness.Store.DeleteAsync(UserId, operation.Id);

        Assert.NotNull(deleted);

        await harness.ViewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Deleted, deleted!));

        Assert.False(harness.ViewModel.HasActiveBookingOperation);
        Assert.NotEmpty(harness.ViewModel.Slots);

        harness.ViewModel.SelectSlotCommand.Execute(harness.ViewModel.Slots[0]);

        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.Outbox.Enqueued.Count);
        Assert.Single(await harness.Store.GetOperationsAsync(UserId));
        Assert.True(harness.ViewModel.IsAwaitingConfirmation);
        Assert.False(harness.ViewModel.IsBooked);
    }

    [Fact]
    public async Task BookAsync_WithoutOutbox_UsesDirectApiPath()
    {
        using var harness = new Harness(withOutbox: false, withSlotCache: false);
        await harness.ViewModel.InitializeAsync(ProfileId);
        await SelectServiceAndSlotAsync(harness.ViewModel);

        await harness.ViewModel.BookCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Bookings.Requests);

        Assert.Equal(BarberServiceId, request.BarberServiceId);
        Assert.Equal(MoscowSalonId, request.SalonId);
        Assert.False(string.IsNullOrWhiteSpace(request.IdempotencyKey));
        Assert.True(harness.ViewModel.IsBooked);
        Assert.True(harness.ViewModel.IsSuccessVisible);
        Assert.False(harness.ViewModel.IsOutboxConfirmed);
    }

    [Fact]
    public async Task InitializeAsync_MediaCache_PrefetchesAvatarAndFourThumbnails()
    {
        using var harness = new Harness(withOutbox: false, withSlotCache: false, withMediaCache: true);
        var photos = Enumerable.Range(1, 6)
            .Select(index => Photo(
                $"/api/media/portfolio/photo-{index}.webp",
                thumbnailUrl: $"/api/media/portfolio/thumb-{index}.webp"))
            .ToList();

        harness.Api.Profile = _ => Task.FromResult(ProfileResponse(
            avatarUrl: "/api/media/avatars/avatar-1.webp",
            photos: photos));

        await harness.ViewModel.InitializeAsync(ProfileId);
        await harness.ViewModel.PrefetchCompletion;

        var urls = Assert.Single(harness.Media.PrefetchCalls);

        Assert.Equal(5, urls.Count);
        Assert.Equal(
            "http://localhost:5243/api/media/avatars/avatar-1.webp?size=md",
            urls[0]);
        Assert.Equal(ExpectedPrefetchUrls, urls.Skip(1));
        Assert.DoesNotContain(
            "http://localhost:5243/api/media/portfolio/photo-1.webp",
            urls);
        Assert.DoesNotContain(
            "http://localhost:5243/api/media/portfolio/photo-5.webp",
            urls);
    }

    [Fact]
    public async Task InitializeAsync_MediaPrefetchFailure_DoesNotAffectProfile()
    {
        using var harness = new Harness(withOutbox: false, withSlotCache: false, withMediaCache: true);

        harness.Api.Profile = _ => Task.FromResult(ProfileResponse(
            avatarUrl: "/api/media/avatars/avatar-1.webp",
            photos: [Photo("/api/media/portfolio/photo-1.webp")]));
        harness.Media.Prefetch = (_, _) => Task.FromException(new InvalidOperationException("boom"));

        await harness.ViewModel.InitializeAsync(ProfileId);
        await harness.ViewModel.PrefetchCompletion;

        Assert.True(harness.ViewModel.HasProfile);
        Assert.Equal("Тимур Мастеров", harness.ViewModel.DisplayName);
        Assert.Null(harness.ViewModel.LoadErrorText);
        Assert.Single(harness.Media.PrefetchCalls);
    }

    [Fact]
    public async Task InitializeAsync_ProfileLoadFailure_DoesNotPrefetchMedia()
    {
        using var harness = new Harness(withOutbox: false, withSlotCache: false, withMediaCache: true);

        harness.Api.Profile = _ => Task.FromException<BarberProfileResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync(ProfileId);
        await harness.ViewModel.PrefetchCompletion;

        Assert.False(harness.ViewModel.HasProfile);
        Assert.Empty(harness.Media.PrefetchCalls);
    }

    private static async Task SelectServiceAndSlotAsync(BarberCardViewModel viewModel)
    {
        await viewModel.SelectServiceAsync(viewModel.ServiceOptions[1]);
        viewModel.SelectSlotCommand.Execute(viewModel.Slots[0]);
    }

    private static BarberProfileResponse ProfileResponse(
        IReadOnlyList<BarberProfileServiceResponse>? services = null,
        IReadOnlyList<BarberProfileSalonResponse>? salons = null,
        string? avatarUrl = null,
        string displayName = "Тимур Мастеров",
        IReadOnlyList<BarberProfilePhotoResponse>? photos = null) =>
        new(
            ProfileId,
            Guid.CreateVersion7(),
            avatarUrl,
            displayName,
            Grade.SeniorBarber,
            null,
            11,
            [],
            [],
            4.8m,
            12,
            [],
            [PaymentMethod.Cash],
            [],
            [],
            string.Empty,
            true,
            true,
            services ?? [Service(BarberServiceId, HairServiceId, "E2E Стрижка", 2400m, 45, isActive: true)],
            salons ?? [Salon(MoscowSalonId, "E2E Studio", "Europe/Moscow", isPrimary: true)],
            [],
            [],
            photos ?? [],
            0,
            null,
            TelegramUsername: null,
            IsTelegramUsernameVerified: false,
            MaxUsername: null);

    private static BarberProfilePhotoResponse Photo(
        string url,
        string? thumbnailUrl = null,
        string? description = null) =>
        new(
            Guid.CreateVersion7(),
            url,
            thumbnailUrl,
            description,
            SortOrder: 0,
            IsPublished: true,
            IsBlocked: false,
            PhotoModerationStatus.Approved,
            RejectionReason: null);

    private static BarberProfileServiceResponse Service(
        Guid barberServiceId,
        Guid hairServiceId,
        string name,
        decimal price,
        int durationMinutes,
        bool isActive,
        ServiceCategory category = ServiceCategory.Haircut,
        string specializationName = "Фейд",
        Guid? specializationId = null) =>
        new(
            barberServiceId,
            hairServiceId,
            name,
            category,
            40,
            price,
            durationMinutes,
            isActive,
            specializationId ?? ServiceSpecializationId,
            specializationName);

    private static BarberProfileSalonResponse Salon(
        Guid salonId,
        string name,
        string timeZoneId,
        bool isPrimary) =>
        new(
            Guid.CreateVersion7(),
            salonId,
            name,
            "ул. Ленина, 1",
            "Москва",
            "Россия",
            timeZoneId,
            PlaceKind.Salon,
            isPrimary,
            []);

    private static BarberSlotsResponse WorkingDay(
        DateOnly date,
        Guid? barberServiceId,
        Guid? hairServiceId,
        Guid salonId,
        params BarberSlotResponse[] slots) =>
        new(
            ProfileId,
            salonId,
            barberServiceId,
            hairServiceId,
            date,
            "Europe/Moscow",
            new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(3)),
            new DateTimeOffset(date.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(3)),
            barberServiceId is null ? 30 : 45,
            IsWorkingDay: true,
            slots);

    private static BarberSlotResponse SlotAt(DateOnly date) => new(
        new DateTimeOffset(date.ToDateTime(new TimeOnly(15, 30)), TimeSpan.Zero),
        new DateTimeOffset(date.ToDateTime(new TimeOnly(16, 15)), TimeSpan.Zero));

    private static BarberSlotResponse SlotAt(
        DateOnly date,
        int hour,
        int minute,
        int durationMinutes) =>
        new(
            new DateTimeOffset(date.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(3)),
            new DateTimeOffset(
                date.ToDateTime(new TimeOnly(hour, minute)).AddMinutes(durationMinutes),
                TimeSpan.FromHours(3)));

    /// <summary>
    /// Два свободных слота одного дня: первый бронируется, второй остаётся для проверки
    /// запрета второй заявки и освобождения после терминального исхода.
    /// </summary>
    private static SlotCacheResult TwoSlotResult(DateOnly date, Guid? hairServiceId, Guid salonId) =>
        new(
            WorkingDay(
                date,
                hairServiceId is null ? null : BarberServiceId,
                hairServiceId,
                salonId,
                SlotAt(date),
                SlotAt(date, 19, 0, 45)),
            SlotCacheFreshness.Fresh,
            null);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Harness : IDisposable
    {
        public Harness(
            bool withOutbox = true,
            bool withSlotCache = true,
            bool withMediaCache = false)
        {
            TokenStore.Tokens = new StoredTokens("access-1", "refresh-1");
            Session = new TokenSession(TokenStore);
            Store = new InMemoryOutboxStore();
            Events = new OutboxEvents();
            Service = new OutboxService(Store, Owner, Events, Sync, Clock);
            Outbox = new CapturingOutbox(Service);
            ViewModel = new BarberCardViewModel(
                Api,
                BarberSearchApiOptions.FromBaseAddress("http://localhost:5243"),
                Bookings,
                Session,
                Clock,
                Account,
                Favorites,
                offline: null,
                outbox: withOutbox ? Outbox : null,
                outboxSync: withOutbox ? Sync : null,
                slotCache: withSlotCache ? SlotCache : null,
                mediaCache: withMediaCache ? Media : null);
        }

        public FakeOwnerProvider Owner { get; } = new(UserId);

        public InMemoryOutboxStore Store { get; }

        public OutboxEvents Events { get; }

        public OutboxService Service { get; }

        public CapturingOutbox Outbox { get; }

        public FakeOutboxSync Sync { get; } = new();

        public FakeAccountApi Account { get; } = new();

        public FakeFavoritesApi Favorites { get; } = new();

        public FakeTokenStore TokenStore { get; } = new();

        public TokenSession Session { get; }

        public BarberCardViewModel ViewModel { get; }

        public FixedTimeProvider Clock { get; } = new(Now);

        public FakeBarberApi Api { get; } = new();

        public FakeBookingsApi Bookings { get; } = new();

        public FakeSlotCache SlotCache { get; } = new();

        public FakeMediaCache Media { get; } = new();

        public void Dispose() => Session.Dispose();
    }

    private sealed class CapturingOutbox(IOutbox inner) : IOutbox
    {
        public List<OutboxEnqueueRequest> Enqueued { get; } = [];

        public Func<OutboxOperation, Task>? AfterEnqueue { get; set; }

        public async Task<OutboxEnqueueResult> EnqueueAsync(
            OutboxEnqueueRequest request,
            CancellationToken cancellationToken = default)
        {
            Enqueued.Add(request);

            var result = await inner.EnqueueAsync(request, cancellationToken);

            if (result.Operation is { } operation && AfterEnqueue is { } after)
            {
                await after(operation);
            }

            return result;
        }

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            CancellationToken cancellationToken = default) =>
            inner.GetOperationsAsync(cancellationToken);

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            OutboxOperationKind kind,
            string? entityKey = null,
            CancellationToken cancellationToken = default) =>
            inner.GetOperationsAsync(kind, entityKey, cancellationToken);

        public Task<bool> RetryAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            inner.RetryAsync(operationId, cancellationToken);

        public Task<bool> DeleteAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            inner.DeleteAsync(operationId, cancellationToken);

        public Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default) =>
            inner.ClearCurrentOwnerAsync(cancellationToken);

        public Task<int> CountUnsentAsync(CancellationToken cancellationToken = default) =>
            inner.CountUnsentAsync(cancellationToken);
    }

    private sealed class FakeSlotCache : ISlotCache
    {
        public Func<Guid, DateOnly, Guid?, Guid, Task<SlotCacheResult>> BarberSlots { get; set; } =
            (profileId, date, hairServiceId, salonId) => Task.FromResult(new SlotCacheResult(
                WorkingDay(date, hairServiceId is null ? null : BarberServiceId, hairServiceId, salonId, SlotAt(date)),
                SlotCacheFreshness.Fresh,
                null));

        public List<SlotCall> Calls { get; } = [];

        public Task<SlotCacheResult> GetBarberSlotsAsync(
            Guid barberProfileId,
            DateOnly slotDate,
            Guid? hairServiceId,
            Guid salonId,
            CancellationToken cancellationToken = default)
        {
            Calls.Add(new SlotCall(barberProfileId, slotDate, hairServiceId, salonId));

            return BarberSlots(barberProfileId, slotDate, hairServiceId, salonId);
        }

        public Task<SlotCacheResult> GetRescheduleSlotsAsync(
            Guid bookingId,
            DateOnly slotDate,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не переносит записи.");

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

    private sealed record SlotCall(
        Guid BarberProfileId,
        DateOnly Date,
        Guid? HairServiceId,
        Guid SalonId);

    private sealed class FakeMediaCache : IMediaCache
    {
        public List<IReadOnlyList<string>> PrefetchCalls { get; } = [];

        public Func<IReadOnlyList<string>, CancellationToken, Task> Prefetch { get; set; } =
            (_, _) => Task.CompletedTask;

        public Task<MediaCacheEntry?> GetAsync(string url, CancellationToken ct = default) =>
            Task.FromResult<MediaCacheEntry?>(null);

        public Task PrefetchAsync(IReadOnlyList<string> urls, CancellationToken ct = default)
        {
            PrefetchCalls.Add(urls.ToList());

            return Prefetch(urls, ct);
        }

        public Task InvalidateAsync(string url, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<MediaCacheStats> GetStatsAsync(CancellationToken ct = default) =>
            Task.FromResult(new MediaCacheStats(0, 0, 0, 0, 0, 0));

        public Task ClearAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeOwnerProvider(Guid? owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(owner);
    }

    private sealed class FakeOutboxSync : IOutboxSync
    {
        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));

        public void RequestSync(OutboxSyncTrigger trigger)
        {
        }
    }

    private sealed class FakeTokenStore : ITokenStore
    {
        public StoredTokens? Tokens { get; set; }

        public Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Tokens);

        public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
        {
            Tokens = tokens;

            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Tokens = null;

            return Task.CompletedTask;
        }
    }

    private sealed class FakeAccountApi : IAccountApi
    {
        public Func<Task<MeResponse>> Me { get; set; } = () => Task.FromResult(
            new MeResponse(UserId, "client@example.com", "Customer", null, true));

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default) => Me();

        public Task<MyProfileResponse> GetMyProfileAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает профиль аккаунта.");

        public Task UpdateProfileAsync(
            Guid userId,
            string firstName,
            string lastName,
            string? phoneNumber,
            string? avatarUrl,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null,
            string? telegramUsername = null,
             string? maxUsername = null) =>
            throw new NotSupportedException("Карточка не правит профиль аккаунта.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не подтверждает email.");
    }

    private sealed class FakeFavoritesApi : IFavoritesApi
    {
        public Func<Task<MyFavoritesResponse>> List { get; set; } =
            () => Task.FromResult(new MyFavoritesResponse([]));

        public Task<MyFavoritesResponse> GetFavoritesAsync(CancellationToken cancellationToken = default) =>
            List();

        public Task AddFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RemoveFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeBarberApi : IBarberSearchApi
    {
        public Func<Guid, Task<BarberProfileResponse>> Profile { get; set; } =
            _ => Task.FromResult(ProfileResponse());

        public Func<DateOnly, Guid?, Guid?, Task<BarberSlotsResponse>> Slots { get; set; } =
            (date, hairServiceId, salonId) => Task.FromResult(WorkingDay(
                date,
                hairServiceId is null ? null : BarberServiceId,
                hairServiceId,
                salonId ?? MoscowSalonId,
                SlotAt(date)));

        public List<SlotsRequest> SlotsCalls { get; } = [];

        public Task<BarberProfileResponse> GetBarberProfileAsync(
            Guid id,
            CancellationToken cancellationToken = default) =>
            Profile(id);

        public Task<BarberSlotsResponse> GetSlotsAsync(
            Guid barberProfileId,
            DateOnly slotDate,
            Guid? hairServiceId,
            Guid? salonId,
            CancellationToken cancellationToken = default)
        {
            SlotsCalls.Add(new SlotsRequest(slotDate, hairServiceId, salonId));

            return Slots(slotDate, hairServiceId, salonId);
        }

        public Task<PagedResponse<BarberSearchItemResponse>> SearchBarbersAsync(
            BarberSearchFilters filters,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не ищет мастеров.");

        public Task<IReadOnlyList<SpecializationResponse>> GetSpecializationsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает справочник специализаций.");

        public Task<IReadOnlyList<HairServiceResponse>> GetHairServicesAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает справочник услуг.");

        public Task<IReadOnlyList<CitySuggestionResponse>> GetCitySuggestionsAsync(
            string query,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает подсказки города.");

        public Task<PagedResponse<ReviewResponse>> GetReviewsAsync(
            Guid barberProfileId,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new PagedResponse<ReviewResponse>([], NextCursor: null));

        public Task<IReadOnlyList<BarberSearch.Contracts.Salons.GetSalonDirectory.SalonDirectoryItemResponse>>
            SearchSalonsAsync(
                string? city,
                string? search,
                CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает каталог салонов.");
    }

    private sealed class FakeBookingsApi : IBookingsApi
    {
        public List<CreateBookingRequest> Requests { get; } = [];

        public Task<Guid> CreateBookingAsync(
            CreateBookingRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);

            return Task.FromResult(CreatedId);
        }

        public Task<PagedResponse<BookingResponse>> GetBookingsAsync(
            BookingScope scope,
            Guid userId,
            string? cursor = null,
            int pageSize = 20,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает список записей.");

        public Task CancelBookingAsync(
            Guid bookingId,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null) =>
            throw new NotSupportedException("Карточка не отменяет записи.");

        public Task<BarberSlotsResponse> GetRescheduleSlotsAsync(
            Guid bookingId,
            DateOnly slotDate,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не переносит записи.");

        public Task RescheduleBookingAsync(
            Guid bookingId,
            DateTimeOffset startAt,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null,
            DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException("Карточка не переносит записи.");
    }

    private sealed record SlotsRequest(DateOnly Date, Guid? HairServiceId, Guid? SalonId);
}
