using System.Net;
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
using BarberSearch.Mobile.Core.Api.Bookings;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Экран «Записи» и события delta: чужие ресурсы игнорируются, активная вкладка перечитывается
/// тихо, pending-наложение и уже загруженная вторая страница не сбрасываются, ошибка чтения
/// оставляет строки, а повторные события не запускают параллельных запросов.
/// </summary>
/// <remarks>
/// Очередь настоящая — <see cref="OutboxService"/> над <see cref="InMemoryOutboxStore"/>, API
/// подменены приватными фейками, часы фиксированы. Метод
/// <see cref="BookingsViewModel.OnSyncAppliedAsync"/> вызывается напрямую: страницы в
/// Core-тестах нет.
/// </remarks>
public sealed class BookingsSyncTests
{
    [Fact]
    public async Task OnSyncAppliedAsync_Bookings_RereadsActiveHistoryTabOnly()
    {
        using var harness = new BookingsSyncHarness();
        var upcoming = BookingsSyncHarness.Booking(BookingsSyncHarness.UpcomingBookingId);
        var history = BookingsSyncHarness.Booking(
            BookingsSyncHarness.HistoryBookingId,
            startAt: new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero),
            status: BookingStatus.Completed);
        harness.Bookings.GetBookings = (scope, _, _) => Task.FromResult(
            scope == BookingScope.Past
                ? BookingsSyncHarness.Page([history])
                : BookingsSyncHarness.Page([upcoming]));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.SelectHistoryCommand.ExecuteAsync(null);
        harness.Bookings.Requests.Clear();

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings);

        var request = Assert.Single(harness.Bookings.Requests);

        Assert.Equal(BookingScope.Past, request.Scope);
        Assert.True(harness.ViewModel.IsHistorySelected);
        Assert.Single(Assert.Single(harness.ViewModel.HistoryGroups));
        Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));
    }

    [Theory]
    [InlineData(SyncResource.Favorites)]
    [InlineData(SyncResource.Reviews)]
    [InlineData(SyncResource.Profile)]
    [InlineData(SyncResource.Support)]
    public async Task OnSyncAppliedAsync_OtherResource_LeavesActiveListUntouched(SyncResource resource)
    {
        using var harness = new BookingsSyncHarness();
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            BookingsSyncHarness.Page([BookingsSyncHarness.Booking(BookingsSyncHarness.UpcomingBookingId)]));

        await harness.ViewModel.InitializeAsync();
        harness.Bookings.Requests.Clear();

        await harness.ViewModel.OnSyncAppliedAsync(resource);

        Assert.Empty(harness.Bookings.Requests);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_PendingCancel_PreservesOverlay()
    {
        using var harness = new BookingsSyncHarness();
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            BookingsSyncHarness.Page([BookingsSyncHarness.Booking(BookingsSyncHarness.UpcomingBookingId)]));
        await harness.Outbox.EnqueueAsync(
            OutboxOperations.CancelBooking(BookingsSyncHarness.UpcomingBookingId));
        await harness.ViewModel.InitializeAsync();
        harness.Bookings.Requests.Clear();

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings);

        Assert.Single(harness.Bookings.Requests);

        var item = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));

        Assert.True(item.HasPendingOperation);
        Assert.Equal(OutboxOperationKind.BookingCancel, item.PendingOperationKind);
        Assert.Equal("Ожидает отправки", item.PendingStatusText);
        Assert.False(item.HasPendingFailure);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_ReadFailure_KeepsLoadedRows()
    {
        using var harness = new BookingsSyncHarness();
        var calls = 0;
        harness.Bookings.GetBookings = (_, _, _) => Interlocked.Increment(ref calls) == 1
            ? Task.FromResult(
                BookingsSyncHarness.Page([BookingsSyncHarness.Booking(BookingsSyncHarness.UpcomingBookingId)]))
            : Task.FromException<PagedResponse<BookingResponse>>(
                new HttpRequestException("Нет связи с сервером."));

        await harness.ViewModel.InitializeAsync();
        var original = Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));
        harness.Bookings.Requests.Clear();

        var exception = await Record.ExceptionAsync(
            () => harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings));

        Assert.Null(exception);
        Assert.Single(harness.Bookings.Requests);
        Assert.Same(original, Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups)));
        Assert.False(harness.ViewModel.ShowError);
        Assert.Null(harness.ViewModel.Announcement);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_RepeatedEvents_DoNotRunParallelRereads()
    {
        using var harness = new BookingsSyncHarness();
        var gate = new TaskCompletionSource<PagedResponse<BookingResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        harness.Bookings.GetBookings = (_, _, _) =>
        {
            var call = Interlocked.Increment(ref calls);

            return call == 1
                ? Task.FromResult(
                    BookingsSyncHarness.Page([BookingsSyncHarness.Booking(BookingsSyncHarness.UpcomingBookingId)]))
                : gate.Task;
        };

        await harness.ViewModel.InitializeAsync();

        var first = harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings);
        var second = harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings);

        await second;

        Assert.Equal(2, calls);
        Assert.False(first.IsCompleted);

        gate.SetResult(BookingsSyncHarness.Page([]));
        await first;

        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task OnSyncAppliedAsync_SilentRefreshInProgress_DoesNotStartSecondReread()
    {
        using var harness = new BookingsSyncHarness();
        var gate = new TaskCompletionSource<PagedResponse<BookingResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        harness.Bookings.GetBookings = (_, _, _) =>
        {
            var call = Interlocked.Increment(ref calls);

            return call == 1
                ? Task.FromResult(
                    BookingsSyncHarness.Page([BookingsSyncHarness.Booking(BookingsSyncHarness.UpcomingBookingId)]))
                : gate.Task;
        };

        await harness.ViewModel.InitializeAsync();

        var refresh = harness.ViewModel.AutoRefreshAsync();
        var sync = harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings);

        await sync;

        Assert.Equal(2, calls);
        Assert.False(refresh.IsCompleted);

        gate.SetResult(BookingsSyncHarness.Page([]));
        await refresh;
    }

    [Fact]
    public async Task OnSyncAppliedAsync_LoadedSecondPage_DoesNotResetList()
    {
        using var harness = new BookingsSyncHarness();
        var firstPage = Enumerable.Range(0, BookingsViewModel.PageSize)
            .Select(index => BookingsSyncHarness.Booking(BookingId(index)))
            .ToList();
        var secondPage = Enumerable.Range(BookingsViewModel.PageSize, 5)
            .Select(index => BookingsSyncHarness.Booking(BookingId(index)))
            .ToList();
        harness.Bookings.GetBookings = (_, _, cursor) => Task.FromResult(
            cursor is null
                ? BookingsSyncHarness.Page(firstPage, "next")
                : BookingsSyncHarness.Page(secondPage));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);
        var before = harness.ViewModel.UpcomingGroups.SelectMany(group => group).Count();

        Assert.Equal(BookingsViewModel.PageSize + 5, before);

        harness.Bookings.Requests.Clear();

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings);

        Assert.Empty(harness.Bookings.Requests);
        Assert.Equal(before, harness.ViewModel.UpcomingGroups.SelectMany(group => group).Count());
    }

    [Fact]
    public async Task OnSyncAppliedAsync_OfflineWithSnapshot_KeepsRowsAndNotice()
    {
        using var harness = new BookingsSyncHarness(withOffline: true);
        harness.Bookings.GetBookings = (_, _, _) => Task.FromResult(
            BookingsSyncHarness.Page([BookingsSyncHarness.Booking(BookingsSyncHarness.UpcomingBookingId)]));

        await harness.ViewModel.InitializeAsync();
        harness.Connectivity.IsOnline = false;
        var requestsBefore = harness.Bookings.Requests.Count;

        await harness.ViewModel.OnSyncAppliedAsync(SyncResource.Bookings);

        Assert.Equal(requestsBefore, harness.Bookings.Requests.Count);
        Assert.Single(Assert.Single(harness.ViewModel.UpcomingGroups));
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.Announcement);
    }

    private static Guid BookingId(int index) =>
        Guid.Parse($"9e500000-0000-4000-8000-{index:D12}");
}

/// <summary>
/// Собранный экран «Записи» с настоящей очередью в памяти и подменёнными клиентами.
/// </summary>
internal sealed class BookingsSyncHarness : IDisposable
{
    public static readonly Guid UserId = Guid.Parse("9e500000-0000-4000-8000-000000000001");
    public static readonly Guid BarberProfileId = Guid.Parse("9e500000-0000-4000-8000-000000000002");
    public static readonly Guid BarberServiceId = Guid.Parse("9e500000-0000-4000-8000-000000000003");
    public static readonly Guid SalonId = Guid.Parse("9e500000-0000-4000-8000-000000000004");
    public static readonly Guid UpcomingBookingId = Guid.Parse("9e500000-0000-4000-8000-000000000011");
    public static readonly Guid HistoryBookingId = Guid.Parse("9e500000-0000-4000-8000-000000000012");
    public static readonly DateTimeOffset Now = new(2026, 11, 14, 22, 0, 0, TimeSpan.Zero);

    public BookingsSyncHarness(bool withOffline = false)
    {
        Tokens.Tokens = new StoredTokens("access-1", "refresh-1");
        Session = new TokenSession(Tokens);

        Account.Me = _ => Task.FromResult(MeOf(UserId));

        Cache = new InMemoryLocalCache(Time);
        Reader = new OfflineReader(Cache, Connectivity, Time);

        Owner = new OutboxFixedOwnerProvider(UserId);
        Outbox = new OutboxService(OutboxStore, Owner, Events, Sync, Time);
        Receipts = new OutboxReceipts(OutboxStore, Owner, Time);

        ViewModel = new BookingsViewModel(
            Bookings,
            Barber,
            Account,
            Session,
            Time,
            autoRetry: null,
            loadMoreAutoRetry: null,
            offline: withOffline ? Reader : null,
            outbox: Outbox,
            outboxSync: Sync,
            receipts: Receipts);
    }

    public BookingsSyncFakeBookingsApi Bookings { get; } = new();

    public BookingsSyncFakeBarberApi Barber { get; } = new();

    public FakeAccountApi Account { get; } = new();

    public FakeTokenStore Tokens { get; } = new();

    public OutboxFakeTimeProvider Time { get; } = new(Now);

    public OutboxEvents Events { get; } = new();

    public BookingsSyncRecordingSync Sync { get; } = new();

    public InMemoryOutboxStore OutboxStore { get; } = new();

    public OutboxFakeConnectivity Connectivity { get; } = new();

    public InMemoryLocalCache Cache { get; }

    public OfflineReader Reader { get; }

    public OutboxFixedOwnerProvider Owner { get; }

    public TokenSession Session { get; }

    public OutboxService Outbox { get; }

    public OutboxReceipts Receipts { get; }

    public BookingsViewModel ViewModel { get; }

    public static BookingResponse Booking(
        Guid id,
        DateTimeOffset? startAt = null,
        BookingStatus status = BookingStatus.Confirmed,
        bool hasReview = false,
        DateTimeOffset updatedAt = default)
    {
        var start = startAt ?? Now.AddDays(5);

        return new BookingResponse(
            id,
            UserId,
            BarberProfileId,
            BarberServiceId,
            SalonId,
            start,
            start.AddMinutes(45),
            2400m,
            status,
            $"idempotency-{id:N}",
            null,
            null,
            null,
            start.AddDays(-1),
            hasReview,
            null,
            updatedAt);
    }

    public static PagedResponse<BookingResponse> Page(
        IReadOnlyList<BookingResponse> items,
        string? nextCursor = null) =>
        new(items, nextCursor);

    public static MeResponse MeOf(Guid id) =>
        new(id, "mobile-sync@barbersearch.test", "Customer", null, IsEmailVerified: true);

    public void Dispose() => Session.Dispose();
}

internal sealed class BookingsSyncFakeBookingsApi : IBookingsApi
{
    public List<BookingsSyncRequest> Requests { get; } = [];

    public List<Guid> CancelCalls { get; } = [];

    public Func<BookingScope, Guid, string?, Task<PagedResponse<BookingResponse>>> GetBookings { get; set; } =
        (_, _, _) => Task.FromResult(BookingsSyncHarness.Page([]));

    public Task<PagedResponse<BookingResponse>> GetBookingsAsync(
        BookingScope scope,
        Guid userId,
        string? cursor = null,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        Requests.Add(new BookingsSyncRequest(scope, userId, cursor, pageSize));

        return GetBookings(scope, userId, cursor);
    }

    public Task CancelBookingAsync(
        Guid bookingId,
        CancellationToken cancellationToken = default,
        string? idempotencyKey = null)
    {
        CancelCalls.Add(bookingId);

        return Task.CompletedTask;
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

internal sealed class BookingsSyncFakeBarberApi : IBarberSearchApi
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

internal sealed class BookingsSyncRecordingSync : IOutboxSync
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

internal sealed record BookingsSyncRequest(BookingScope Scope, Guid UserId, string? Cursor, int PageSize);
