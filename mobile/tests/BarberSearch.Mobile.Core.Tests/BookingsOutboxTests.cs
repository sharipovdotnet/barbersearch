using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberSlots;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Bookings.CreateBooking;
using BarberSearch.Contracts.Bookings.GetBookings;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.HairServices.GetHairServices;
using BarberSearch.Contracts.Specializations.GetSpecializations;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Bookings;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Экран «Записи» с очередью: отмена записи и создание отзыва ставятся в outbox, строка не
/// исчезает и не подтверждается до события <c>Completed</c>, а ошибки показывают причину,
/// «Повторить» и «Удалить».
/// </summary>
/// <remarks>
/// Очередь настоящая — <see cref="OutboxService"/> над <see cref="InMemoryOutboxStore"/>, API
/// подменён приватными фейками. События очереди ViewModel обрабатывает методом
/// <see cref="BookingsViewModel.OnOutboxChangedAsync"/> напрямую: страницы в Core-тестах нет.
/// </remarks>
public sealed class BookingsOutboxTests
{
    private static readonly Guid UserId = Guid.Parse("9e400000-0000-4000-8000-000000000001");
    private static readonly Guid BarberProfileId = Guid.Parse("9e400000-0000-4000-8000-000000000002");
    private static readonly Guid BarberServiceId = Guid.Parse("9e400000-0000-4000-8000-000000000003");
    private static readonly Guid SalonId = Guid.Parse("9e400000-0000-4000-8000-000000000004");
    private static readonly Guid FirstBookingId = Guid.Parse("9e400000-0000-4000-8000-000000000011");
    private static readonly Guid HistoryBookingId = Guid.Parse("9e400000-0000-4000-8000-000000000012");

    private static readonly DateTimeOffset Now = new(2026, 11, 14, 22, 0, 0, TimeSpan.Zero);

    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string CancelFailedText = "Не удалось отменить запись.";
    private const string CancelInvalidStatusText = "Запись уже нельзя отменить.";
    private const string BookingNotFoundText = "Запись не найдена.";
    private const string AlreadyReviewedText = "По этой записи уже есть отзыв — второй оставить нельзя.";

    [Fact]
    public async Task CancelBookingAsync_WithOutbox_EnqueuesCancelAndKeepsRowPending()
    {
        using var harness = new Harness();
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            Page([Booking(FirstBookingId, startAt: At(2026, 11, 20, 15, 30))]));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(Assert.Single(viewModel.UpcomingGroups));

        var failure = await viewModel.CancelBookingAsync(item);

        Assert.Null(failure);
        Assert.Empty(harness.Bookings.CancelCalls);
        Assert.Single(viewModel.UpcomingGroups);
        Assert.Same(item, Assert.Single(viewModel.UpcomingGroups[0]));
        Assert.Null(viewModel.Announcement);
        Assert.False(viewModel.IsAnnouncementVisible);
        Assert.True(item.HasPendingOperation);
        Assert.Equal(OutboxOperationKind.BookingCancel, item.PendingOperationKind);
        Assert.Equal("Ожидает отправки", item.PendingStatusText);
        Assert.False(item.HasPendingFailure);

        var operation = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));

        Assert.Equal(OutboxOperationKind.BookingCancel, operation.Kind);
        Assert.Equal(OutboxEntityKeys.Booking(FirstBookingId), operation.EntityKey);
        Assert.Equal(operation.Id, item.PendingOperationId);
        Assert.False(string.IsNullOrWhiteSpace(operation.IdempotencyKey));

        var payload = System.Text.Json.JsonSerializer.Deserialize<BookingCancelPayload>(
            operation.PayloadJson,
            ApiJson.Options);

        Assert.NotNull(payload);
        Assert.Equal(FirstBookingId, payload!.BookingId);
        Assert.Contains(OutboxSyncTrigger.Enqueue, harness.Sync.Triggers);
    }

    [Fact]
    public async Task CancelBookingAsync_WithoutOutbox_UsesDirectApi()
    {
        using var harness = new Harness(withOutbox: false);
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            Page([Booking(FirstBookingId, startAt: At(2026, 11, 20, 15, 30))]));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(Assert.Single(viewModel.UpcomingGroups));
        var when = item.MomentText;

        var failure = await viewModel.CancelBookingAsync(item);

        Assert.Null(failure);
        Assert.Equal(new[] { FirstBookingId }, harness.Bookings.CancelCalls);
        Assert.Empty(viewModel.UpcomingGroups);
        Assert.Equal(BookingText.CancelAnnouncement(when), viewModel.Announcement);
    }

    [Fact]
    public async Task CancelBookingAsync_StorageUnavailable_ReturnsErrorAndKeepsRow()
    {
        var stub = new StubOutbox(
            new OutboxEnqueueResult(OutboxOperationOutcome.StorageUnavailable, null));
        using var harness = new Harness(viewModelOutbox: stub);
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            Page([Booking(FirstBookingId, startAt: At(2026, 11, 20, 15, 30))]));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(Assert.Single(viewModel.UpcomingGroups));

        var failure = await viewModel.CancelBookingAsync(item);

        Assert.Equal(CancelFailedText, failure);
        Assert.False(item.IsCancelling);
        Assert.False(item.HasPendingOperation);
        Assert.Null(viewModel.Announcement);
        Assert.Same(item, Assert.Single(Assert.Single(viewModel.UpcomingGroups)));
        Assert.Single(stub.Requests);
        Assert.Equal(OutboxOperationKind.BookingCancel, stub.Requests[0].Kind);
        Assert.Empty(harness.Bookings.CancelCalls);
    }

    [Fact]
    public async Task CancelBookingAsync_NoSession_ShowsGateWithoutPending()
    {
        var stub = new StubOutbox(new OutboxEnqueueResult(OutboxOperationOutcome.NoSession, null));
        using var harness = new Harness(viewModelOutbox: stub);
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            Page([Booking(FirstBookingId, startAt: At(2026, 11, 20, 15, 30))]));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(Assert.Single(viewModel.UpcomingGroups));

        var failure = await viewModel.CancelBookingAsync(item);

        Assert.Null(failure);
        Assert.True(viewModel.ShowGate);
        Assert.False(viewModel.IsSignedIn);
        Assert.False(item.HasPendingOperation);
        Assert.Null(viewModel.Announcement);
        Assert.Empty(harness.Bookings.CancelCalls);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedCancel_RemovesRowShowsBannerAndRefreshes()
    {
        using var harness = new Harness();
        var calls = 0;
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            Interlocked.Increment(ref calls) == 1
                ? Page([Booking(FirstBookingId, startAt: At(2026, 11, 20, 15, 30))])
                : Page([]));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(Assert.Single(viewModel.UpcomingGroups));
        var when = item.MomentText;

        await viewModel.CancelBookingAsync(item);

        var operation = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));
        await harness.OutboxStore.CompleteAsync(UserId, operation.Id);

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, operation));

        Assert.Empty(await harness.OutboxStore.GetOperationsAsync(UserId));
        Assert.Empty(viewModel.UpcomingGroups);
        Assert.Equal(BookingText.CancelAnnouncement(when), viewModel.Announcement);
        Assert.Equal(2, calls);
        Assert.True(viewModel.IsUpcomingSelected);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_FailedCancelInvalidStatus_ShowsReasonAndRefreshes()
    {
        using var harness = new Harness();
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            Page([Booking(FirstBookingId, startAt: At(2026, 11, 20, 15, 30))]));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(Assert.Single(viewModel.UpcomingGroups));

        await viewModel.CancelBookingAsync(item);

        var operation = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));
        var failed = await harness.OutboxStore.MarkAsync(
            UserId,
            operation.Id,
            OutboxOperationStatus.Failed,
            409,
            "booking.cancel.invalidStatus",
            ["booking.cancel.invalidStatus"],
            null,
            Now);

        var requestsBefore = harness.Bookings.Requests.Count;

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        var current = Assert.Single(Assert.Single(viewModel.UpcomingGroups));

        Assert.True(current.HasPendingOperation);
        Assert.True(current.HasPendingFailure);
        Assert.Equal("Не отправлено", current.PendingStatusText);
        Assert.Equal(CancelInvalidStatusText, current.PendingFailureText);
        Assert.Null(viewModel.Announcement);
        Assert.Equal(requestsBefore + 1, harness.Bookings.Requests.Count);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_FailedCancelNotFound_ShowsNotFoundTextAndRefreshes()
    {
        using var harness = new Harness();
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            Page([Booking(FirstBookingId, startAt: At(2026, 11, 20, 15, 30))]));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(Assert.Single(viewModel.UpcomingGroups));

        await viewModel.CancelBookingAsync(item);

        var operation = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));
        var failed = await harness.OutboxStore.MarkAsync(
            UserId,
            operation.Id,
            OutboxOperationStatus.Failed,
            404,
            "booking.notFound",
            ["booking.notFound"],
            null,
            Now);

        var requestsBefore = harness.Bookings.Requests.Count;

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        var current = Assert.Single(Assert.Single(viewModel.UpcomingGroups));

        Assert.Equal(BookingNotFoundText, current.PendingFailureText);
        Assert.Equal(requestsBefore + 1, harness.Bookings.Requests.Count);
    }

    [Fact]
    public async Task InitializeAsync_PendingCancelInOutbox_ShowsPendingStateOnLoadedRow()
    {
        using var harness = new Harness();
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            Page([Booking(FirstBookingId, startAt: At(2026, 11, 20, 15, 30))]));

        await harness.Outbox.EnqueueAsync(OutboxOperations.CancelBooking(FirstBookingId));
        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.True(item.HasPendingOperation);
        Assert.Equal(OutboxOperationKind.BookingCancel, item.PendingOperationKind);
        Assert.Equal("Ожидает отправки", item.PendingStatusText);
        Assert.Equal(1, harness.Account.Calls);
    }

    [Fact]
    public async Task InitializeAsync_PendingReviewCreate_DisablesReviewOnCompletedRow()
    {
        using var harness = new Harness();
        harness.Bookings.GetBookings = (scope, _, _) => Task.FromResult(
            scope == BookingScope.Past
                ? Page([CompletedBooking()])
                : Page([]));

        await harness.Outbox.EnqueueAsync(
            OutboxOperations.CreateReview(HistoryBookingId, 5, "Отличная стрижка"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.SelectHistoryCommand.ExecuteAsync(null);

        var item = Assert.Single(Assert.Single(harness.ViewModel.HistoryGroups));

        Assert.True(item.HasPendingOperation);
        Assert.Equal(OutboxOperationKind.ReviewCreate, item.PendingOperationKind);
        Assert.Equal("Ожидает отправки", item.PendingStatusText);
        Assert.False(item.CanReview);
        Assert.False(item.HasReview);
        Assert.False(item.ShowReviewSent);
        Assert.False(item.HasPendingFailure);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedReview_ClearsPendingAndRefreshesServerState()
    {
        using var harness = new Harness();
        var calls = 0;
        harness.Bookings.GetBookings = (scope, _, _) =>
        {
            if (scope != BookingScope.Past)
            {
                return Task.FromResult(Page([]));
            }

            return Task.FromResult(Interlocked.Increment(ref calls) == 1
                ? Page([CompletedBooking()])
                : Page([CompletedBooking(hasReview: true)]));
        };

        await harness.Outbox.EnqueueAsync(
            OutboxOperations.CreateReview(HistoryBookingId, 5, null));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.SelectHistoryCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;
        var item = Assert.Single(Assert.Single(viewModel.HistoryGroups));

        Assert.False(item.ShowReviewSent);

        var operation = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));
        await harness.OutboxStore.CompleteAsync(UserId, operation.Id);

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, operation));

        var refreshed = Assert.Single(Assert.Single(viewModel.HistoryGroups));

        Assert.Equal(2, calls);
        Assert.False(refreshed.HasPendingOperation);
        Assert.True(refreshed.HasReview);
        Assert.True(refreshed.ShowReviewSent);
        Assert.False(refreshed.CanReview);
        Assert.Equal(BookingText.ReviewSubmittedAnnouncement, viewModel.Announcement);
    }

    [Fact]
    public async Task OnOutboxChangedAsync_FailedReviewUniqueViolation_ShowsReasonAndRefreshes()
    {
        using var harness = new Harness();
        harness.Bookings.GetBookings = (scope, _, _) => Task.FromResult(
            scope == BookingScope.Past
                ? Page([CompletedBooking()])
                : Page([]));

        await harness.Outbox.EnqueueAsync(
            OutboxOperations.CreateReview(HistoryBookingId, 4, "Хорошо"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.SelectHistoryCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;
        var operation = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));
        var failed = await harness.OutboxStore.MarkAsync(
            UserId,
            operation.Id,
            OutboxOperationStatus.Failed,
            409,
            "review.add.uniqueViolation",
            ["review.add.uniqueViolation"],
            null,
            Now);

        var pastRequestsBefore = harness.Bookings.Requests.Count(request => request.Scope == BookingScope.Past);

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        var current = Assert.Single(Assert.Single(viewModel.HistoryGroups));

        Assert.True(current.HasPendingOperation);
        Assert.True(current.HasPendingFailure);
        Assert.Equal(AlreadyReviewedText, current.PendingFailureText);
        Assert.False(current.CanReview);
        Assert.False(current.HasReview);
        Assert.False(current.ShowReviewSent);
        Assert.Equal(
            pastRequestsBefore + 1,
            harness.Bookings.Requests.Count(request => request.Scope == BookingScope.Past));
    }

    [Fact]
    public async Task RetryPendingAsync_FailedCancel_ReturnsOperationToPendingWithSameKey()
    {
        using var harness = new Harness();
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            Page([Booking(FirstBookingId, startAt: At(2026, 11, 20, 15, 30))]));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(Assert.Single(viewModel.UpcomingGroups));

        await viewModel.CancelBookingAsync(item);

        var operation = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));
        await harness.OutboxStore.MarkAsync(
            UserId,
            operation.Id,
            OutboxOperationStatus.Failed,
            409,
            "booking.cancel.invalidStatus",
            ["booking.cancel.invalidStatus"],
            null,
            Now);

        var failed = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed));

        var current = Assert.Single(Assert.Single(viewModel.UpcomingGroups));

        Assert.True(current.HasPendingFailure);

        await viewModel.RetryPendingAsync(current);

        var retried = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));

        Assert.Equal(OutboxOperationStatus.Pending, retried.Status);
        Assert.Equal(operation.IdempotencyKey, retried.IdempotencyKey);
        Assert.Equal(operation.Id, retried.Id);
        Assert.Equal("Ожидает отправки", current.PendingStatusText);
        Assert.False(current.HasPendingFailure);
        Assert.Contains(OutboxSyncTrigger.ManualRetry, harness.Sync.Triggers);
    }

    [Fact]
    public async Task DeletePendingAsync_FailedCancel_RemovesOperationAndClearsPending()
    {
        using var harness = new Harness();
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            Page([Booking(FirstBookingId, startAt: At(2026, 11, 20, 15, 30))]));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(Assert.Single(viewModel.UpcomingGroups));

        await viewModel.CancelBookingAsync(item);

        var operation = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));
        var failed = await harness.OutboxStore.MarkAsync(
            UserId,
            operation.Id,
            OutboxOperationStatus.Failed,
            404,
            "booking.notFound",
            ["booking.notFound"],
            null,
            Now);

        await viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Failed, failed!));

        var current = Assert.Single(Assert.Single(viewModel.UpcomingGroups));

        Assert.True(current.HasPendingFailure);

        await viewModel.DeletePendingAsync(current);

        Assert.Empty(await harness.OutboxStore.GetOperationsAsync(UserId));
        Assert.False(current.HasPendingOperation);
        Assert.False(current.HasPendingFailure);
        Assert.Equal(string.Empty, current.PendingStatusText);
        Assert.True(current.CanCancel);
        Assert.Same(current, Assert.Single(Assert.Single(viewModel.UpcomingGroups)));
    }

    [Fact]
    public async Task OnOutboxChangedAsync_CompletedEventsDuringRefresh_RefreshesAtMostOnceAtATime()
    {
        using var harness = new Harness();
        var gate = new TaskCompletionSource<PagedResponse<BookingResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        harness.Bookings.GetBookings = (_, _, _) =>
        {
            var call = Interlocked.Increment(ref calls);

            return call == 1
                ? Task.FromResult(Page([Booking(FirstBookingId, startAt: At(2026, 11, 20, 15, 30))]))
                : gate.Task;
        };

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(Assert.Single(viewModel.UpcomingGroups));

        await viewModel.CancelBookingAsync(item);

        var operation = Assert.Single(await harness.OutboxStore.GetOperationsAsync(UserId));
        await harness.OutboxStore.CompleteAsync(UserId, operation.Id);

        var first = viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, operation));
        var second = viewModel.OnOutboxChangedAsync(
            new OutboxChangedEventArgs(OutboxChangeKind.Completed, operation));

        await second;

        Assert.Equal(2, calls);
        Assert.False(first.IsCompleted);

        gate.SetResult(Page([]));

        await first;

        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task AutoRefreshAsync_Timer_RequestsOutboxSyncWithScreenTimer()
    {
        using var harness = new Harness();

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.AutoRefreshAsync();

        Assert.Contains(OutboxSyncTrigger.ScreenTimer, harness.Sync.Triggers);
    }

    [Fact]
    public async Task RefreshCommand_PullToRefresh_RequestsOutboxSyncWithPullToRefresh()
    {
        using var harness = new Harness();

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Contains(OutboxSyncTrigger.PullToRefresh, harness.Sync.Triggers);
    }

    private static DateTimeOffset At(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    private static BookingResponse Booking(
        Guid id,
        DateTimeOffset? startAt = null,
        BookingStatus status = BookingStatus.Confirmed,
        bool hasReview = false) =>
        new(
            id,
            UserId,
            BarberProfileId,
            BarberServiceId,
            SalonId,
            startAt ?? At(2026, 11, 20, 15, 30),
            (startAt ?? At(2026, 11, 20, 15, 30)).AddMinutes(45),
            2400m,
            status,
            $"idempotency-{id:N}",
            null,
            null,
            null,
            (startAt ?? At(2026, 11, 20, 15, 30)).AddDays(-1),
            hasReview);

    private static BookingResponse CompletedBooking(bool hasReview = false) =>
        Booking(HistoryBookingId, At(2026, 10, 1, 9, 0), BookingStatus.Completed, hasReview);

    private static PagedResponse<BookingResponse> Page(
        IReadOnlyList<BookingResponse> items,
        string? nextCursor = null) =>
        new(items, nextCursor);

    private static MeResponse MeOf(Guid id) =>
        new(id, "mobile-outbox@barbersearch.test", "Customer", null, IsEmailVerified: true);

    /// <summary>
    /// Собранный экран: настоящая очередь в памяти, подменённые клиенты и управляемые часы.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(
            bool withOutbox = true,
            IOutbox? viewModelOutbox = null)
        {
            Tokens.Tokens = new StoredTokens("access-1", "refresh-1");

            Session = new TokenSession(Tokens);
            Owner = new FixedOwnerProvider(UserId);
            Outbox = new OutboxService(OutboxStore, Owner, Events, Sync, Time);

            ViewModel = new BookingsViewModel(
                Bookings,
                Barber,
                Account,
                Session,
                Time,
                autoRetry: null,
                loadMoreAutoRetry: null,
                offline: null,
                outbox: withOutbox ? viewModelOutbox ?? Outbox : null,
                outboxSync: withOutbox ? Sync : null);
        }

        public FakeBookingsApi Bookings { get; } = new();

        public FakeBarberApi Barber { get; } = new();

        public FakeAccountApi Account { get; } = new();

        public FakeTokenStore Tokens { get; } = new();

        public FixedTimeProvider Time { get; } = new(Now);

        public OutboxEvents Events { get; } = new();

        public RecordingSync Sync { get; } = new();

        public InMemoryOutboxStore OutboxStore { get; } = new();

        public FixedOwnerProvider Owner { get; }

        public TokenSession Session { get; }

        public OutboxService Outbox { get; }

        public BookingsViewModel ViewModel { get; }

        public void Dispose() => Session.Dispose();
    }

    private sealed class FixedOwnerProvider(Guid? owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(owner);
    }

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

    /// <summary>
    /// Очередь с заранее заданным исходом постановки: нужна для <c>NoSession</c> и сбоя
    /// хранилища, которые настоящий сервис даёт на разных владельцах и путях.
    /// </summary>
    private sealed class StubOutbox(OutboxEnqueueResult enqueueResult) : IOutbox
    {
        public List<OutboxEnqueueRequest> Requests { get; } = [];

        public Task<OutboxEnqueueResult> EnqueueAsync(
            OutboxEnqueueRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);

            return Task.FromResult(enqueueResult);
        }

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OutboxOperation>>([]);

        public Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
            OutboxOperationKind kind,
            string? entityKey = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OutboxOperation>>([]);

        public Task<bool> RetryAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> DeleteAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<int> CountUnsentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }

    private sealed class FakeBookingsApi : IBookingsApi
    {
        public List<Guid> CancelCalls { get; } = [];

        public List<BookingsRequest> Requests { get; } = [];

        public Func<BookingScope, Guid, string?, Task<PagedResponse<BookingResponse>>> GetBookings { get; set; } =
            (_, _, _) => Task.FromResult(Page([]));

        public Func<Guid, Task> Cancel { get; set; } = _ => Task.CompletedTask;

        public Task<PagedResponse<BookingResponse>> GetBookingsAsync(
            BookingScope scope,
            Guid userId,
            string? cursor = null,
            int pageSize = 20,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(new BookingsRequest(scope, userId, cursor, pageSize));

            return GetBookings(scope, userId, cursor);
        }

        public Task CancelBookingAsync(
            Guid bookingId,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null)
        {
            CancelCalls.Add(bookingId);

            return Cancel(bookingId);
        }

        public Task RescheduleBookingAsync(
            Guid bookingId,
            DateTimeOffset startAt,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null,
            DateTimeOffset? expectedUpdatedAt = null) =>
            throw new NotSupportedException("Экран записей не переносит брони в этих проверках.");

        public Task<Guid> CreateBookingAsync(
            CreateBookingRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не создаёт брони.");

        public Task<BarberSlotsResponse> GetRescheduleSlotsAsync(
            Guid bookingId,
            DateOnly slotDate,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает слоты переноса.");
    }

    private sealed class FakeBarberApi : IBarberSearchApi
    {
        public Task<BarberProfileResponse> GetBarberProfileAsync(
            Guid id,
            CancellationToken cancellationToken = default) =>
            Task.FromException<BarberProfileResponse>(
                new HttpRequestException("Карточка мастера в этих проверках не нужна."));

        public Task<PagedResponse<BarberSearchItemResponse>> SearchBarbersAsync(
            BarberSearchFilters filters,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не ищет мастеров.");

        public Task<IReadOnlyList<SpecializationResponse>> GetSpecializationsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает справочник специализаций.");

        public Task<IReadOnlyList<HairServiceResponse>> GetHairServicesAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает справочник услуг.");

        public Task<IReadOnlyList<CitySuggestionResponse>> GetCitySuggestionsAsync(
            string query,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает подсказки города.");

        public Task<BarberSlotsResponse> GetSlotsAsync(
            Guid barberProfileId,
            DateOnly slotDate,
            Guid? hairServiceId,
            Guid? salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает слоты мастера.");

        public Task<PagedResponse<BarberSearch.Contracts.Reviews.GetReviews.ReviewResponse>> GetReviewsAsync(
            Guid barberProfileId,
            string? cursor = null,
            int? pageSize = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает отзывы мастера.");

        public Task<IReadOnlyList<BarberSearch.Contracts.Salons.GetSalonDirectory.SalonDirectoryItemResponse>>
            SearchSalonsAsync(
                string? city,
                string? search,
                CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает каталог салонов.");
    }

    private sealed class FakeAccountApi : IAccountApi
    {
        public int Calls { get; private set; }

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default)
        {
            Calls++;

            return Task.FromResult(MeOf(UserId));
        }

        public Task<BarberSearch.Contracts.Users.Me.MyProfileResponse> GetMyProfileAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не читает профиль кабинета.");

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
            throw new NotSupportedException("Экран записей не сохраняет профиль.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран записей не отправляет письмо подтверждения.");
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

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private readonly DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed record BookingsRequest(BookingScope Scope, Guid UserId, string? Cursor, int PageSize);
}
