using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Admin;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-чтения админской очереди обращений в поддержку: снимок строк и курсора,
/// пометка о сохранённых данных и прежние ошибки без кэша.
/// </summary>
/// <remarks>
/// Кэш настоящий (<see cref="InMemoryLocalCache"/>), ридер — настоящий
/// <see cref="OfflineReader"/>, подменены только API, сеть и часы. Так проверяется тот же
/// путь, что в приложении, без файла SQLite и платформы.
/// </remarks>
public sealed class AdminSupportRequestsOfflineTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InitializeAsync_Online_WritesFirstPageSnapshotToCache()
    {
        var harness = new OfflineHarness();
        var first = RequestOf(customerName: "Первый клиент");
        var second = RequestOf(customerName: "Второй клиент");
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page([first, second], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        var entry = await harness.Cache.ReadAsync<AdminSupportRequestsSnapshot>(
            CacheKeys.User("admin:support:awaiting"));

        Assert.NotNull(entry);
        var snapshot = entry!.Value;
        Assert.Equal("cursor-1", snapshot.NextCursor);
        Assert.Equal(first.Id, snapshot.Items[0].Id);
        Assert.Equal(second.Id, snapshot.Items[1].Id);
        Assert.False(harness.ViewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task LoadMoreAsync_Online_WritesCombinedSnapshotWithNewCursor()
    {
        var (harness, ids) = await SeedTwoPagesAsync();

        var entry = await harness.Cache.ReadAsync<AdminSupportRequestsSnapshot>(
            CacheKeys.User("admin:support:awaiting"));

        Assert.NotNull(entry);
        var snapshot = entry!.Value;
        Assert.Equal("cursor-2", snapshot.NextCursor);
        Assert.Equal<Guid>(ids, snapshot.Items.Select(item => item.Id));
        Assert.Equal<Guid>(ids, harness.ViewModel.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithSnapshot_RestoresRowsCursorAndNotice()
    {
        var (seeded, ids) = await SeedTwoPagesAsync();
        var cached = await seeded.Cache.ReadAsync<AdminSupportRequestsSnapshot>(
            CacheKeys.User("admin:support:awaiting"));
        Assert.NotNull(cached);
        var savedAt = cached!.SavedAt;

        var offline = seeded.Restart();
        offline.Connectivity.IsOnline = false;

        await offline.ViewModel.InitializeAsync();

        var viewModel = offline.ViewModel;

        Assert.Equal<Guid>(ids, viewModel.Items.Select(item => item.Id));
        Assert.True(viewModel.CanLoadMore);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(savedAt), viewModel.OfflineNotice);
        Assert.Equal(AdminText.UpdatedAt(savedAt), viewModel.UpdatedAtText);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.ShowEmptyState);
        Assert.Empty(offline.Api.Filters);
    }

    [Fact]
    public async Task LoadMoreAsync_OfflineWithSnapshot_ShowsLoadMoreErrorAndKeepsRows()
    {
        var (seeded, ids) = await SeedTwoPagesAsync();
        var offline = seeded.Restart();
        offline.Connectivity.IsOnline = false;

        await offline.ViewModel.InitializeAsync();
        await offline.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var viewModel = offline.ViewModel;

        Assert.True(viewModel.ShowLoadMoreError);
        Assert.Equal(AdminErrorText.Network, viewModel.LoadMoreError);
        Assert.Equal<Guid>(ids, viewModel.Items.Select(item => item.Id));
        Assert.True(viewModel.HasOfflineNotice);
        Assert.True(viewModel.CanLoadMore);
        Assert.Empty(offline.Api.Filters);
    }

    [Fact]
    public async Task LoadMoreAsync_ServerErrorWithSnapshot_ShowsLoadMoreErrorAndKeepsRows()
    {
        var (harness, ids) = await SeedTwoPagesAsync();
        harness.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                ApiError(HttpStatusCode.InternalServerError, "server.error"));

        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowLoadMoreError);
        Assert.Equal("Не удалось загрузить ещё обращения.", viewModel.LoadMoreError);
        Assert.Equal<Guid>(ids, viewModel.Items.Select(item => item.Id));
        Assert.True(viewModel.CanLoadMore);
        Assert.False(viewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task AutoRefreshAsync_OfflineWithSnapshot_KeepsRowsAndNoticeWithoutNetwork()
    {
        var (seeded, ids) = await SeedTwoPagesAsync();
        var offline = seeded.Restart();
        offline.Connectivity.IsOnline = false;

        await offline.ViewModel.InitializeAsync();
        await offline.ViewModel.AutoRefreshAsync();

        var viewModel = offline.ViewModel;

        Assert.Equal<Guid>(ids, viewModel.Items.Select(item => item.Id));
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.RefreshError);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.ShowError);
        Assert.Empty(offline.Api.Filters);
    }

    [Fact]
    public async Task AutoRefreshAsync_FreshPage_ClearsOfflineNotice()
    {
        var (seeded, _) = await SeedTwoPagesAsync();
        var offline = seeded.Restart();
        offline.Connectivity.IsOnline = false;

        await offline.ViewModel.InitializeAsync();
        Assert.True(offline.ViewModel.HasOfflineNotice);

        offline.Connectivity.IsOnline = true;
        var fresh = RequestOf(customerName: "Свежий клиент");
        offline.Api.GetPage = (_, _, _) => Task.FromResult(Page([fresh], null));

        await offline.ViewModel.AutoRefreshAsync();

        var viewModel = offline.ViewModel;

        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(fresh.Id, Assert.Single(viewModel.Items).Id);
        Assert.Single(offline.Api.Filters);
        Assert.Null(viewModel.RefreshError);
        Assert.False(viewModel.ShowError);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCache_ShowsNetworkErrorWithoutNetworkCall()
    {
        var harness = new OfflineHarness();
        harness.Connectivity.IsOnline = false;

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.Equal(AdminErrorText.Network, viewModel.ErrorMessage);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.False(viewModel.ShowContent);
        Assert.Empty(viewModel.Items);
        Assert.Empty(harness.Api.Filters);
    }

    [Fact]
    public async Task InitializeAsync_ExpiredSnapshot_ShowsNetworkError()
    {
        var harness = new OfflineHarness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page([RequestOf()], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        harness.Clock.Moment = Now + CacheDurations.UserData + TimeSpan.FromMinutes(1);

        var offline = harness.Restart();
        offline.Connectivity.IsOnline = false;

        await offline.ViewModel.InitializeAsync();

        Assert.True(offline.ViewModel.ShowError);
        Assert.Equal(AdminErrorText.Network, offline.ViewModel.ErrorMessage);
        Assert.False(offline.ViewModel.HasOfflineNotice);
        Assert.Empty(offline.ViewModel.Items);
        Assert.Empty(offline.Api.Filters);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithEmptySnapshot_ShowsEmptyStateAndNotice()
    {
        var harness = new OfflineHarness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page([], null));

        await harness.ViewModel.InitializeAsync();

        var offline = harness.Restart();
        offline.Connectivity.IsOnline = false;

        await offline.ViewModel.InitializeAsync();

        var viewModel = offline.ViewModel;

        Assert.True(viewModel.ShowEmptyState);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.False(viewModel.CanLoadMore);
        Assert.False(viewModel.ShowError);
        Assert.Empty(viewModel.Items);
        Assert.Empty(offline.Api.Filters);
    }

    [Fact]
    public async Task SelectFilterAsync_Online_WritesSnapshotToFilterSpecificKey()
    {
        var harness = new OfflineHarness();
        var awaiting = RequestOf(customerName: "Ждущий клиент");
        var closed = RequestOf(customerName: "Закрытый клиент", status: SupportRequestStatus.Closed);
        harness.Api.GetPage = (filter, _, _) => Task.FromResult(
            filter == AdminSupportFilter.Awaiting
                ? Page([awaiting], "cursor-a")
                : Page([closed], "cursor-c"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.SelectFilterCommand.ExecuteAsync(AdminSupportFilter.Closed);

        var awaitingEntry = await harness.Cache.ReadAsync<AdminSupportRequestsSnapshot>(
            CacheKeys.User("admin:support:awaiting"));
        var closedEntry = await harness.Cache.ReadAsync<AdminSupportRequestsSnapshot>(
            CacheKeys.User("admin:support:closed"));

        Assert.NotNull(awaitingEntry);
        Assert.NotNull(closedEntry);
        var awaitingSnapshot = awaitingEntry!.Value;
        var closedSnapshot = closedEntry!.Value;
        Assert.Equal(awaiting.Id, Assert.Single(awaitingSnapshot.Items).Id);
        Assert.Equal(closed.Id, Assert.Single(closedSnapshot.Items).Id);
        Assert.Equal("cursor-a", awaitingSnapshot.NextCursor);
        Assert.Equal("cursor-c", closedSnapshot.NextCursor);
        Assert.Null(await harness.Cache.ReadAsync<AdminSupportRequestsSnapshot>(
            CacheKeys.User("admin:support:waiting")));
    }

    [Fact]
    public async Task SelectFilterAsync_Offline_UsesSnapshotForSelectedFilter()
    {
        var harness = new OfflineHarness();
        var awaiting = RequestOf(customerName: "Ждущий клиент");
        var closed = RequestOf(customerName: "Закрытый клиент", status: SupportRequestStatus.Closed);
        harness.Api.GetPage = (filter, _, _) => Task.FromResult(
            filter == AdminSupportFilter.Awaiting
                ? Page([awaiting], "cursor-a")
                : Page([closed], "cursor-c"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.SelectFilterCommand.ExecuteAsync(AdminSupportFilter.Closed);

        var offline = harness.Restart();
        offline.Connectivity.IsOnline = false;

        await offline.ViewModel.InitializeAsync();
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(awaiting.Id, Assert.Single(offline.ViewModel.Items).Id);

        await offline.ViewModel.SelectFilterCommand.ExecuteAsync(AdminSupportFilter.Closed);

        Assert.Equal(closed.Id, Assert.Single(offline.ViewModel.Items).Id);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Empty(offline.Api.Filters);
    }

    [Fact]
    public async Task InitializeAsync_UnauthorizedWithSnapshot_EndsSessionInsteadOfShowingCache()
    {
        var seeded = await SeedOnePageAsync();
        var restarted = seeded.Restart();
        restarted.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await restarted.ViewModel.InitializeAsync();

        Assert.True(restarted.ViewModel.ShowSignInRequired);
        Assert.False(restarted.ViewModel.ShowError);
        Assert.Empty(restarted.ViewModel.Items);
        Assert.False(restarted.ViewModel.HasOfflineNotice);
        Assert.False(restarted.ViewModel.ShowContent);
        Assert.False(await restarted.Session.IsAuthenticatedAsync());
    }

    [Fact]
    public async Task InitializeAsync_ForbiddenWithSnapshot_ShowsForbiddenInsteadOfShowingCache()
    {
        var seeded = await SeedOnePageAsync();
        var restarted = seeded.Restart();
        restarted.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await restarted.ViewModel.InitializeAsync();

        Assert.True(restarted.ViewModel.ShowForbidden);
        Assert.False(restarted.ViewModel.ShowError);
        Assert.Empty(restarted.ViewModel.Items);
        Assert.False(restarted.ViewModel.HasOfflineNotice);
        Assert.False(restarted.ViewModel.ShowContent);
    }

    [Fact]
    public async Task InitializeAsync_NotFoundWithSnapshot_ShowsErrorInsteadOfShowingCache()
    {
        var seeded = await SeedOnePageAsync();
        var restarted = seeded.Restart();
        restarted.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                ApiError(HttpStatusCode.NotFound, "support.request.notFound"));

        await restarted.ViewModel.InitializeAsync();

        Assert.True(restarted.ViewModel.ShowError);
        Assert.Equal("Не удалось загрузить обращения.", restarted.ViewModel.ErrorMessage);
        Assert.Empty(restarted.ViewModel.Items);
        Assert.False(restarted.ViewModel.HasOfflineNotice);
        Assert.False(restarted.ViewModel.ShowContent);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_KeepsApiOnlyBehavior()
    {
        var seeded = await SeedOnePageAsync();
        var restarted = seeded.Restart();
        restarted.Api.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminSupportRequestSummaryResponse>>(
                new HttpRequestException("refused"));

        var viewModel = new AdminSupportRequestsViewModel(
            restarted.Api,
            restarted.Session,
            restarted.Clock);

        await viewModel.InitializeAsync();

        Assert.True(viewModel.ShowError);
        Assert.Equal(AdminErrorText.Network, viewModel.ErrorMessage);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Empty(viewModel.Items);
        Assert.Single(restarted.Api.Filters);
    }

    private static async Task<OfflineHarness> SeedOnePageAsync()
    {
        var harness = new OfflineHarness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(
            Page([RequestOf(customerName: "Сохранённый клиент")], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        return harness;
    }

    private static async Task<(OfflineHarness Harness, List<Guid> Ids)> SeedTwoPagesAsync()
    {
        var harness = new OfflineHarness();
        var firstPage = Enumerable.Range(0, AdminSupportRequestsViewModel.PageSize)
            .Select(index => RequestOf(customerName: $"Клиент {index}"))
            .ToList();
        var secondPage = Enumerable.Range(0, 2)
            .Select(index => RequestOf(customerName: $"Второй {index}"))
            .ToList();
        harness.Api.GetPage = (_, cursor, _) => Task.FromResult(cursor is null
            ? Page(firstPage, "cursor-1")
            : Page(secondPage, "cursor-2"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var ids = firstPage
            .Concat(secondPage)
            .Select(request => request.Id)
            .ToList();

        return (harness, ids);
    }

    private static PagedResponse<AdminSupportRequestSummaryResponse> Page(
        IReadOnlyList<AdminSupportRequestSummaryResponse> items,
        string? nextCursor) =>
        new(items, nextCursor);

    private static AdminSupportRequestSummaryResponse RequestOf(
        string customerName = "Ева Клиентова",
        string email = "eva@example.com",
        SupportRequestStatus status = SupportRequestStatus.AwaitingSupport,
        Guid? id = null) =>
        new(
            id ?? Guid.CreateVersion7(),
            SupportTopic.Payment,
            status,
            Now.AddDays(-5),
            Now.AddDays(-3),
            false,
            "Не могу отменить запись",
            SupportMessageSender.Customer,
            new AdminSupportCustomerResponse(
                Guid.CreateVersion7(),
                email,
                customerName,
                UserRole.Customer));

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Часы с управляемым моментом: срок жизни снимка проверяется без ожидания.
    /// </summary>
    private sealed class OfflineFixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Moment { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Moment;
    }

    /// <summary>
    /// Подсказка о сети с переключаемым состоянием.
    /// </summary>
    private sealed class OfflineFakeConnectivity : IConnectivity
    {
        private bool _isOnline = true;

        public bool IsOnline
        {
            get => _isOnline;
            set
            {
                if (_isOnline == value)
                {
                    return;
                }

                _isOnline = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public event EventHandler? Changed;
    }

    /// <summary>
    /// Собранный экран: настоящий ридер над кэшем в памяти, подменённые API и сессия.
    /// </summary>
    private sealed class OfflineHarness
    {
        public OfflineHarness(
            OfflineFixedTimeProvider? clock = null,
            InMemoryLocalCache? cache = null,
            OfflineFakeConnectivity? connectivity = null)
        {
            Clock = clock ?? new OfflineFixedTimeProvider(Now);
            Cache = cache ?? new InMemoryLocalCache(Clock);
            Connectivity = connectivity ?? new OfflineFakeConnectivity();
            Store = new OfflineFakeTokenStore
            {
                Tokens = new StoredTokens("access-1", "refresh-1"),
            };
            Session = new TokenSession(Store);

            var reader = new OfflineReader(Cache, Connectivity, Clock);
            ViewModel = new AdminSupportRequestsViewModel(Api, Session, Clock, offline: reader);
        }

        public OfflineFixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public OfflineFakeConnectivity Connectivity { get; }

        public OfflineFakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public OfflineFakeAdminSupportApi Api { get; } = new();

        public AdminSupportRequestsViewModel ViewModel { get; }

        public OfflineHarness Restart() => new(Clock, Cache, Connectivity);
    }

    /// <summary>
    /// Подменённый клиент обращений: страницы по фильтру и курсору.
    /// </summary>
    private sealed class OfflineFakeAdminSupportApi : IAdminSupportApi
    {
        public List<AdminSupportFilter> Filters { get; } = [];

        public List<string?> Cursors { get; } = [];

        public Func<AdminSupportFilter, string?, int, Task<PagedResponse<AdminSupportRequestSummaryResponse>>> GetPage { get; set; } =
            (_, _, _) => Task.FromResult(Page([], null));

        public Task<PagedResponse<AdminSupportRequestSummaryResponse>> GetRequestsAsync(
            AdminSupportFilter filter,
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            Filters.Add(filter);
            Cursors.Add(cursor);

            return GetPage(filter, cursor, pageSize);
        }

        public Task<AdminSupportRequestDetailResponse> GetRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не читает карточку.");

        public Task<AdminSupportMessageResponse> SendMessageAsync(
            Guid requestId,
            string body,
            string clientMessageId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не отвечает в обращение.");

        public Task MarkReadAsync(Guid requestId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не отмечает прочтение.");

        public Task<AdminSupportRequestDetailResponse> CloseRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не закрывает обращения.");

        public Task<AdminSupportRequestDetailResponse> ReopenRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не переоткрывает обращения.");
    }

    /// <summary>
    /// Подменённое хранилище пары токенов.
    /// </summary>
    private sealed class OfflineFakeTokenStore : ITokenStore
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
}
