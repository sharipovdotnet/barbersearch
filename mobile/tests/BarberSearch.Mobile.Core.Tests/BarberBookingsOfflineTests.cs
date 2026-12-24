using System.Net;
using System.Text.Json;
using BarberSearch.Contracts.Bookings.Barber;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Офлайн-чтение раздела «Записи» кабинета мастера: снимки скоупов, пометка о кэше,
/// автообновление без сети и действия только онлайн.
/// </summary>
public sealed class BarberBookingsOfflineTests
{
    private const string NetworkErrorText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    private static readonly TimeSpan[] QuietSchedule =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
    ];

    [Fact]
    public async Task ActivateAsync_Online_WritesScopeSnapshots()
    {
        var harness = new Harness();
        var row = Booking(BarberCabinetFixtures.BookingId, start: BarberCabinetFixtures.TodayAt(10));
        var history = Booking(
            BarberCabinetFixtures.SecondBookingId,
            BookingStatus.Completed,
            BarberCabinetFixtures.TodayAt(9));
        var tomorrow = Booking(
            Guid.NewGuid(),
            start: BarberCabinetFixtures.TodayAt(10).AddDays(1));

        harness.Bookings.Page = (scope, cursor, _, _) => Task.FromResult(
            scope == "past"
                ? Page([history], "past-next")
                : cursor is null
                    ? Page([row], "upcoming-next")
                    : Page([tomorrow]));

        await harness.ActivateAsync();

        var upcomingEntry = await harness.Cache.ReadAsync<JsonElement>(
            CacheKeys.User("barber-bookings:upcoming"));
        var pastEntry = await harness.Cache.ReadAsync<JsonElement>(
            CacheKeys.User("barber-bookings:past"));

        Assert.NotNull(upcomingEntry);
        Assert.NotNull(pastEntry);

        var upcomingPayload = upcomingEntry!.Value;
        var pastPayload = pastEntry!.Value;

        Assert.Null(upcomingPayload.GetProperty("nextCursor").GetString());
        Assert.Equal("past-next", pastPayload.GetProperty("nextCursor").GetString());
        Assert.Equal(2, upcomingPayload.GetProperty("items").GetArrayLength());
        Assert.Equal(1, pastPayload.GetProperty("items").GetArrayLength());
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
    }

    [Fact]
    public async Task ActivateAsync_Offline_ShowsCachedSnapshotWithNotice()
    {
        var harness = new Harness();
        var row = Booking(BarberCabinetFixtures.BookingId, start: BarberCabinetFixtures.TodayAt(10));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([row]));

        await harness.ActivateAsync();
        harness.ViewModel.Deactivate();

        harness.Connectivity.IsOnline = false;
        var requestsBefore = harness.Bookings.PageRequests.Count;
        var offline = harness.NewViewModel();

        offline.Initialize(BarberCabinetFixtures.BarberProfileId);
        await offline.ActivateAsync();

        Assert.Equal(requestsBefore, harness.Bookings.PageRequests.Count);
        Assert.True(offline.ShowList);
        Assert.Contains(offline.Items, item => !item.IsGap && item.Id == row.Id);
        Assert.True(offline.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(BarberCabinetFixtures.Now), offline.OfflineNotice);
    }

    [Fact]
    public async Task ActivateAsync_OfflineWithoutCache_ShowsPreviousErrorAndSkipsNetwork()
    {
        var harness = new Harness(online: false);

        await harness.ActivateAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.True(viewModel.HasError);
        Assert.Equal(NetworkErrorText, viewModel.ErrorMessage);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Empty(harness.Bookings.PageRequests);
        viewModel.Deactivate();
    }

    [Fact]
    public async Task AutoRefreshAsync_Offline_KeepsRowsAndShowsNotice()
    {
        var harness = new Harness();
        var row = Booking(BarberCabinetFixtures.BookingId, start: BarberCabinetFixtures.TodayAt(10));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([row]));

        await harness.ActivateAsync();

        harness.Connectivity.IsOnline = false;
        var requestsBefore = harness.Bookings.PageRequests.Count;
        var itemsBefore = harness.ViewModel.Items.Count;

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Equal(requestsBefore, harness.Bookings.PageRequests.Count);
        Assert.Equal(itemsBefore, harness.ViewModel.Items.Count);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasError);
        Assert.True(harness.ViewModel.ShowList);
        Assert.True(harness.ViewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task AutoRefreshAsync_FreshResponse_ClearsOfflineNotice()
    {
        var harness = new Harness();
        var first = Booking(BarberCabinetFixtures.BookingId, start: BarberCabinetFixtures.TodayAt(10));
        var replacement = Booking(
            BarberCabinetFixtures.SecondBookingId,
            start: BarberCabinetFixtures.TodayAt(11));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([first]));

        await harness.ActivateAsync();

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.AutoRefreshAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([replacement]));
        harness.Connectivity.IsOnline = true;

        await harness.ViewModel.AutoRefreshAsync();

        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Contains(
            harness.ViewModel.Items,
            item => !item.IsGap && item.Id == replacement.Id);
    }

    [Fact]
    public async Task GoNextAsync_Offline_KeepsRowsAndShowsLoadMoreError()
    {
        var harness = new Harness();
        var row = Booking(
            BarberCabinetFixtures.BookingId,
            BookingStatus.Completed,
            BarberCabinetFixtures.TodayAt(10));

        harness.Bookings.Page = (scope, cursor, _, _) => Task.FromResult(
            scope != "past"
                ? EmptyPage()
                : cursor is null
                    ? Page([row], "cursor-1")
                    : Page([Booking(Guid.NewGuid(), start: BarberCabinetFixtures.TodayAt(12))]));

        await harness.ActivateAsync();
        await harness.ViewModel.SelectPastCommand.ExecuteAsync(null);

        harness.Connectivity.IsOnline = false;
        var requestsBefore = harness.Bookings.PageRequests.Count;

        await harness.ViewModel.GoNextCommand.ExecuteAsync(null);

        Assert.Equal(requestsBefore, harness.Bookings.PageRequests.Count);
        Assert.Equal(NetworkErrorText, harness.ViewModel.PageError);
        Assert.True(harness.ViewModel.HasNext);
        Assert.Equal("cursor-1", harness.ViewModel.NextCursor);
        Assert.False(harness.ViewModel.HasError);
        Assert.Contains(harness.ViewModel.Items, item => !item.IsGap && item.Id == row.Id);
    }

    [Fact]
    public async Task GoNextAsync_Online_ExtendsSnapshotWithCursor()
    {
        var harness = new Harness();
        var first = Booking(
            BarberCabinetFixtures.BookingId,
            BookingStatus.Completed,
            BarberCabinetFixtures.TodayAt(10));
        var second = Booking(
            BarberCabinetFixtures.SecondBookingId,
            BookingStatus.Completed,
            BarberCabinetFixtures.TodayAt(12));

        harness.Bookings.Page = (scope, cursor, _, _) => Task.FromResult(
            scope != "past"
                ? EmptyPage()
                : cursor is null
                    ? Page([first], "cursor-1")
                    : Page([second], "cursor-2"));

        await harness.ActivateAsync();
        await harness.ViewModel.SelectPastCommand.ExecuteAsync(null);
        await harness.ViewModel.GoNextCommand.ExecuteAsync(null);
        harness.ViewModel.Deactivate();

        harness.Connectivity.IsOnline = false;
        var requestsBefore = harness.Bookings.PageRequests.Count;
        var offline = harness.NewViewModel();

        offline.Initialize(BarberCabinetFixtures.BarberProfileId);
        await offline.ActivateAsync();
        await offline.SelectPastCommand.ExecuteAsync(null);

        Assert.Equal(requestsBefore, harness.Bookings.PageRequests.Count);
        Assert.Equal(2, offline.Items.Count(item => !item.IsGap));
        Assert.Contains(offline.Items, item => !item.IsGap && item.Id == first.Id);
        Assert.Contains(offline.Items, item => !item.IsGap && item.Id == second.Id);
        Assert.Equal("cursor-2", offline.NextCursor);
        Assert.True(offline.HasNext);
        Assert.True(offline.HasOfflineNotice);
    }

    [Fact]
    public async Task ActivateAsync_Offline_RestoresEachScopeFromItsOwnKey()
    {
        var harness = new Harness();
        var upcoming = Booking(BarberCabinetFixtures.BookingId, start: BarberCabinetFixtures.TodayAt(10));
        var history = Booking(
            BarberCabinetFixtures.SecondBookingId,
            BookingStatus.Completed,
            BarberCabinetFixtures.TodayAt(9));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? Page([history]) : Page([upcoming]));

        await harness.ActivateAsync();
        harness.ViewModel.Deactivate();

        harness.Connectivity.IsOnline = false;
        var requestsBefore = harness.Bookings.PageRequests.Count;
        var offline = harness.NewViewModel();

        offline.Initialize(BarberCabinetFixtures.BarberProfileId);
        await offline.ActivateAsync();

        Assert.Single(offline.Items, item => !item.IsGap && item.Id == upcoming.Id);
        Assert.DoesNotContain(offline.Items, item => !item.IsGap && item.Id == history.Id);

        await offline.SelectPastCommand.ExecuteAsync(null);
        Assert.Single(offline.Items, item => !item.IsGap && item.Id == history.Id);
        Assert.DoesNotContain(offline.Items, item => !item.IsGap && item.Id == upcoming.Id);
        Assert.Equal(requestsBefore, harness.Bookings.PageRequests.Count);
    }

    [Fact]
    public async Task SelectCalendarDate_OfflineBeyondCachedPage_ShowsIncompleteWithNotice()
    {
        var harness = new Harness();
        var selected = BarberCabinetFixtures.Today.AddDays(20);
        var row = Booking(
            BarberCabinetFixtures.BookingId,
            start: BarberCabinetFixtures.TodayAt(10));

        await harness.Cache.WriteAsync(
            CacheKeys.User("barber-bookings:upcoming"),
            new PagedResponse<BarberBookingResponse>([row], "cursor-1"));
        await harness.Cache.WriteAsync(
            CacheKeys.User("barber-bookings:past"),
            new PagedResponse<BarberBookingResponse>([], null));

        harness.Connectivity.IsOnline = false;
        var offline = harness.NewViewModel();

        offline.Initialize(BarberCabinetFixtures.BarberProfileId);
        await offline.ActivateAsync();

        var requestsBefore = harness.Bookings.PageRequests.Count;

        await offline.SelectCalendarDateAsync(selected);

        Assert.Equal(requestsBefore, harness.Bookings.PageRequests.Count);
        Assert.Equal(selected, offline.SelectedDate);
        Assert.False(offline.ShowEmpty);
        Assert.True(offline.ShowError);
        Assert.Equal("Не удалось загрузить ещё записи.", offline.ErrorMessage);
        Assert.True(offline.HasOfflineNotice);
        offline.Deactivate();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "Сессия истекла — войдите снова.")]
    [InlineData(HttpStatusCode.NotFound, "Не удалось загрузить записи.")]
    public async Task ActivateAsync_TerminalResponse_IsNotReplacedByCache(
        HttpStatusCode statusCode,
        string expectedError)
    {
        var harness = new Harness();
        var row = Booking(BarberCabinetFixtures.BookingId, start: BarberCabinetFixtures.TodayAt(10));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([row]));

        await harness.ActivateAsync();
        harness.ViewModel.Deactivate();
        var requestsBefore = harness.Bookings.PageRequests.Count;

        harness.Bookings.Page = (_, _, _, _) =>
            Task.FromException<PagedResponse<BarberBookingResponse>>(
                BarberCabinetApiError.Create(statusCode, "booking.test"));
        var online = harness.NewViewModel();

        online.Initialize(BarberCabinetFixtures.BarberProfileId);
        await online.ActivateAsync();

        Assert.Equal(requestsBefore + 2, harness.Bookings.PageRequests.Count);
        Assert.True(online.ShowError);
        Assert.Equal(expectedError, online.ErrorMessage);
        Assert.False(online.HasOfflineNotice);
        Assert.DoesNotContain(online.Items, item => !item.IsGap && item.Id == row.Id);
    }

    [Fact]
    public async Task ActivateAsync_OfflineAfterTtl_ShowsPreviousError()
    {
        var harness = new Harness();
        var row = Booking(BarberCabinetFixtures.BookingId, start: BarberCabinetFixtures.TodayAt(10));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([row]));

        await harness.ActivateAsync();
        harness.ViewModel.Deactivate();

        harness.Connectivity.IsOnline = false;
        harness.Time.Now = BarberCabinetFixtures.Now.AddDays(31);
        var requestsBefore = harness.Bookings.PageRequests.Count;
        var offline = harness.NewViewModel();

        offline.Initialize(BarberCabinetFixtures.BarberProfileId);
        await offline.ActivateAsync();

        Assert.Equal(requestsBefore, harness.Bookings.PageRequests.Count);
        Assert.True(offline.ShowError);
        Assert.Equal(NetworkErrorText, offline.ErrorMessage);
        Assert.False(offline.HasOfflineNotice);
        Assert.Empty(offline.Items);
        offline.Deactivate();
    }

    [Fact]
    public async Task ConfirmAsync_Offline_KeepsCacheAndRowUnchanged()
    {
        var harness = new Harness();
        var pending = Booking(
            BarberCabinetFixtures.BookingId,
            BookingStatus.Pending,
            BarberCabinetFixtures.TodayAt(10));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([pending]));

        await harness.ActivateAsync();

        var item = harness.ViewModel.Items.First(row => !row.IsGap && row.Id == pending.Id);

        harness.Connectivity.IsOnline = false;
        harness.Bookings.Confirm = (_, _) => Task.FromException(new HttpRequestException("offline"));

        var confirmed = await harness.ViewModel.ConfirmAsync(item);

        Assert.False(confirmed);
        Assert.Single(harness.Bookings.ConfirmRequests);
        Assert.Equal(BookingStatus.Pending, item.Status);
        Assert.Equal(NetworkErrorText, item.ActionError);
        Assert.False(harness.ViewModel.HasAnnouncement);
        Assert.False(item.IsBusy);

        harness.ViewModel.Deactivate();
        var offline = harness.NewViewModel();

        offline.Initialize(BarberCabinetFixtures.BarberProfileId);
        await offline.ActivateAsync();

        var restored = offline.Items.First(row => !row.IsGap && row.Id == pending.Id);

        Assert.Equal(BookingStatus.Pending, restored.Status);
    }

    [Fact]
    public async Task ConfirmAsync_OnlineThenReload_UpdatesCachedSnapshot()
    {
        var harness = new Harness();
        var pending = Booking(
            BarberCabinetFixtures.BookingId,
            BookingStatus.Pending,
            BarberCabinetFixtures.TodayAt(10));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([pending]));

        await harness.ActivateAsync();

        var item = harness.ViewModel.Items.First(row => !row.IsGap && row.Id == pending.Id);
        var confirmed = await harness.ViewModel.ConfirmAsync(item);

        Assert.True(confirmed);
        Assert.Equal(BookingStatus.Confirmed, item.Status);

        var confirmedRow = Booking(
            BarberCabinetFixtures.BookingId,
            BookingStatus.Confirmed,
            BarberCabinetFixtures.TodayAt(10));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([confirmedRow]));

        await harness.ViewModel.ReloadAsync();
        harness.ViewModel.Deactivate();

        harness.Connectivity.IsOnline = false;
        var offline = harness.NewViewModel();

        offline.Initialize(BarberCabinetFixtures.BarberProfileId);
        await offline.ActivateAsync();

        var restored = offline.Items.First(row => !row.IsGap && row.Id == pending.Id);

        Assert.Equal(BookingStatus.Confirmed, restored.Status);
    }

    [Fact]
    public async Task ActivateAsync_WithoutOfflineReader_UsesApiOnly()
    {
        var harness = new Harness(useOfflineReader: false);
        var row = Booking(BarberCabinetFixtures.BookingId, start: BarberCabinetFixtures.TodayAt(10));

        harness.Bookings.Page = (scope, _, _, _) => Task.FromResult(
            scope == "past" ? EmptyPage() : Page([row]));

        await harness.ActivateAsync();

        Assert.Equal(2, harness.Bookings.PageRequests.Count);
        Assert.Contains(harness.ViewModel.Items, item => !item.IsGap && item.Id == row.Id);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(await harness.Cache.ReadAsync<JsonElement>(
            CacheKeys.User("barber-bookings:upcoming")));
    }

    private static BarberBookingResponse Booking(
        Guid id,
        BookingStatus status = BookingStatus.Confirmed,
        DateTimeOffset? start = null)
    {
        var value = start ?? BarberCabinetFixtures.TodayAt(10);

        return BarberCabinetFixtures.Booking(
            id: id,
            status: status,
            startAt: value,
            endAt: value.AddHours(1));
    }

    private static PagedResponse<BarberBookingResponse> Page(
        IReadOnlyList<BarberBookingResponse> items,
        string? nextCursor = null) =>
        new(items, nextCursor);

    private static PagedResponse<BarberBookingResponse> EmptyPage() => new([], null);

    /// <summary>
    /// Собранный раздел с настоящим ридером поверх кэша в памяти.
    /// </summary>
    private sealed class Harness
    {
        public Harness(bool online = true, bool useOfflineReader = true)
        {
            Connectivity = new FakeConnectivity { IsOnline = online };
            Time = new MutableTimeProvider(BarberCabinetFixtures.Now);
            Cache = new InMemoryLocalCache(Time);
            Reader = new OfflineReader(Cache, Connectivity, Time);
            ViewModel = CreateViewModel(useOfflineReader ? Reader : null);
        }

        public FakeBarberBookingsApi Bookings { get; } = new();

        public FakeConnectivity Connectivity { get; }

        public MutableTimeProvider Time { get; }

        public InMemoryLocalCache Cache { get; }

        public OfflineReader Reader { get; }

        public BarberBookingsViewModel ViewModel { get; }

        public async Task ActivateAsync()
        {
            ViewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
            await ViewModel.ActivateAsync();
        }

        public BarberBookingsViewModel NewViewModel() => CreateViewModel(Reader);

        private BarberBookingsViewModel CreateViewModel(IOfflineReader? reader) =>
            new(
                Bookings,
                Time,
                CreateQuietLoop(),
                CreateQuietLoop(),
                reader);

        /// <summary>
        /// Цикл, который ждёт отмены: тест не зависит от настоящих пауз повтора.
        /// </summary>
        private static AutoRetryLoop CreateQuietLoop() =>
            new(
                static (_, cancellationToken) =>
                    BarberCabinetRetry.WaitForCancellationAsync(cancellationToken),
                QuietSchedule);
    }

    /// <summary>
    /// Даёт тесту включить и выключить сеть без платформы.
    /// </summary>
    private sealed class FakeConnectivity : IConnectivity
    {
        public bool IsOnline { get; set; }

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }

    /// <summary>
    /// Часы, которые тест может перевести вперёд для проверки срока жизни кэша.
    /// </summary>
    private sealed class MutableTimeProvider : TimeProvider
    {
        public MutableTimeProvider(DateTimeOffset now) => Now = now;

        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
