using System.Net;
using BarberSearch.Contracts.BarberRequests.Admin;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.BarberRequests;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Admin;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-чтения очереди заявок «Стать мастером»: снимок на фильтр, курсор и пометка.
/// </summary>
/// <remarks>
/// Кэш в памяти и фиксированные часы: проверяется поведение экрана, а не файловая система.
/// Сетевую подсказку переключает тест, а ридер настоящий — экран не должен знать о сети сам.
/// Решения по заявке живут в карточке, поэтому очередь проверяет только чтение.
/// </remarks>
public sealed class AdminRequestsOfflineTests
{
    private const string PendingKey = "user:admin:requests:pending";
    private const string AllKey = "user:admin:requests:all";

    private const string NetworkErrorText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    private const string LoadErrorText = "Не удалось загрузить заявки.";
    private const string LoadMoreErrorText = "Не удалось загрузить ещё заявки.";

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InitializeAsync_OnlinePending_WritesSnapshotUnderPendingFilterKey()
    {
        var harness = new OfflineHarness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page(
            [
                RequestOf(displayName: "Первый Мастер"),
                RequestOf(displayName: "Второй Мастер"),
            ],
            "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.True(harness.ViewModel.HasUpdatedAt);
        Assert.Equal(PendingKey, CacheKeys.User("admin:requests:pending"));
        Assert.Collection(
            harness.ViewModel.Items,
            first => Assert.Equal("Первый Мастер", first.DisplayName),
            second => Assert.Equal("Второй Мастер", second.DisplayName));

        var entry = await harness.Cache.ReadAsync<AdminRequestsSnapshot>(PendingKey);

        Assert.NotNull(entry);
        Assert.Equal(Now, entry!.SavedAt);
        Assert.Equal("cursor-1", entry.Value.NextCursor);
        Assert.Collection(
            entry.Value.Items,
            first => Assert.Equal("Первый Мастер", first.DisplayName),
            second => Assert.Equal("Второй Мастер", second.DisplayName));

        // Снимок принадлежит только своему фильтру: соседний статус пуст.
        Assert.Null(await harness.Cache.ReadAsync<AdminRequestsSnapshot>(AllKey));
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithPendingSnapshot_RestoresItemsCursorAndNotice()
    {
        var online = new OfflineHarness();
        online.Api.GetPage = (_, _, _) => Task.FromResult(Page(
            [
                RequestOf(displayName: "Первый Мастер"),
                RequestOf(displayName: "Второй Мастер"),
            ],
            "cursor-1"));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.Collection(
            offline.ViewModel.Items,
            first => Assert.Equal("Первый Мастер", first.DisplayName),
            second => Assert.Equal("Второй Мастер", second.DisplayName));
        Assert.True(offline.ViewModel.CanLoadMore);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), offline.ViewModel.OfflineNotice);
        Assert.False(offline.ViewModel.ShowError);
        Assert.Equal(0, offline.Api.Calls);
        Assert.True(offline.ViewModel.HasUpdatedAt);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutSnapshot_ShowsExistingErrorWithoutCallingNetwork()
    {
        var harness = new OfflineHarness();
        harness.Connectivity.IsOnline = false;
        await harness.Session.EnsureLoadedAsync();

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal(0, harness.Api.Calls);
        Assert.True(harness.Session.IsAuthenticated);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithExpiredSnapshot_ShowsExistingError()
    {
        var online = new OfflineHarness();
        online.Api.GetPage = (_, _, _) => Task.FromResult(Page([RequestOf()], null));
        await online.ViewModel.InitializeAsync();

        online.Clock.Now = Now.AddDays(31);
        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.True(offline.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, offline.ViewModel.ErrorMessage);
        Assert.False(offline.ViewModel.HasOfflineNotice);
        Assert.Empty(offline.ViewModel.Items);
        Assert.Equal(0, offline.Api.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflinePendingWithOnlyAllSnapshot_ShowsExistingError()
    {
        var clock = new MutableTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);

        await cache.WriteAsync(AllKey, new AdminRequestsSnapshot([RequestOf()], "cursor-1"));

        var harness = new OfflineHarness(
            cache,
            clock,
            new FakeConnectivity { IsOnline = false });

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal(0, harness.Api.Calls);
    }

    [Fact]
    public async Task SelectFilterAsync_OfflineWithBothSnapshots_ReadsFilterKey()
    {
        var online = new OfflineHarness();
        online.Api.GetPage = (filter, _, _) => Task.FromResult(filter == AdminRequestListFilter.Pending
            ? Page([RequestOf(displayName: "Из очереди")], null)
            : Page([RequestOf(displayName: "Из всех")], "cursor-1"));

        await online.ViewModel.InitializeAsync();
        await online.ViewModel.SelectFilterCommand.ExecuteAsync(AdminRequestListFilter.All);

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);

        await offline.ViewModel.InitializeAsync();
        await offline.ViewModel.SelectFilterCommand.ExecuteAsync(AdminRequestListFilter.All);

        Assert.True(offline.ViewModel.IsAllFilter);
        var item = Assert.Single(offline.ViewModel.Items);
        Assert.Equal("Из всех", item.DisplayName);
        Assert.True(offline.ViewModel.CanLoadMore);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), offline.ViewModel.OfflineNotice);
        Assert.Equal(0, offline.Api.Calls);
        Assert.Equal(AllKey, CacheKeys.User("admin:requests:all"));
    }

    [Fact]
    public async Task LoadMoreAsync_Online_AppendsPageAndRewritesSnapshot()
    {
        var harness = new OfflineHarness();
        harness.Api.GetPage = (_, cursor, _) => Task.FromResult(cursor is null
            ? Page(
                [RequestOf(displayName: "Первый"), RequestOf(displayName: "Второй")],
                "cursor-1")
            : Page([RequestOf(displayName: "Третий")], null));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Collection(
            harness.ViewModel.Items,
            first => Assert.Equal("Первый", first.DisplayName),
            second => Assert.Equal("Второй", second.DisplayName),
            third => Assert.Equal("Третий", third.DisplayName));
        Assert.False(harness.ViewModel.CanLoadMore);
        Assert.False(harness.ViewModel.HasOfflineNotice);

        var entry = await harness.Cache.ReadAsync<AdminRequestsSnapshot>(PendingKey);

        Assert.NotNull(entry);
        Assert.Null(entry!.Value.NextCursor);
        Assert.Collection(
            entry.Value.Items,
            first => Assert.Equal("Первый", first.DisplayName),
            second => Assert.Equal("Второй", second.DisplayName),
            third => Assert.Equal("Третий", third.DisplayName));

        // Холодный старт без сети восстанавливает обе страницы и их курсор.
        harness.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(harness.Cache, harness.Clock, harness.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.Collection(
            offline.ViewModel.Items,
            first => Assert.Equal("Первый", first.DisplayName),
            second => Assert.Equal("Второй", second.DisplayName),
            third => Assert.Equal("Третий", third.DisplayName));
        Assert.False(offline.ViewModel.CanLoadMore);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(0, offline.Api.Calls);
    }

    [Fact]
    public async Task LoadMoreAsync_OfflineWithSnapshot_KeepsRowsCursorAndShowsExistingError()
    {
        var harness = new OfflineHarness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page(
            [
                RequestOf(displayName: "Первый"),
                RequestOf(displayName: "Второй"),
            ],
            "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Collection(
            harness.ViewModel.Items,
            first => Assert.Equal("Первый", first.DisplayName),
            second => Assert.Equal("Второй", second.DisplayName));
        Assert.True(harness.ViewModel.CanLoadMore);
        Assert.True(harness.ViewModel.ShowLoadMoreError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.LoadMoreError);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.Calls);

        // Неудачная догрузка не переписывает снимок: он остаётся тем же показом.
        var entry = await harness.Cache.ReadAsync<AdminRequestsSnapshot>(PendingKey);

        Assert.NotNull(entry);
        Assert.Equal("cursor-1", entry!.Value.NextCursor);
        Assert.Collection(
            entry.Value.Items,
            first => Assert.Equal("Первый", first.DisplayName),
            second => Assert.Equal("Второй", second.DisplayName));
    }

    [Fact]
    public async Task LoadMoreAsync_ServerFailureWithSnapshot_KeepsRowsAndShowsExistingServerText()
    {
        var harness = new OfflineHarness();
        harness.Api.GetPage = (_, cursor, _) => cursor is null
            ? Task.FromResult(Page([RequestOf(displayName: "Первый")], "cursor-1"))
            : Task.FromException<PagedResponse<AdminBarberRequestResponse>>(
                ApiError(HttpStatusCode.InternalServerError, "internal.database"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Первый", item.DisplayName);
        Assert.True(harness.ViewModel.CanLoadMore);
        Assert.True(harness.ViewModel.ShowLoadMoreError);
        Assert.Equal(LoadMoreErrorText, harness.ViewModel.LoadMoreError);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(2, harness.Api.Calls);

        var entry = await harness.Cache.ReadAsync<AdminRequestsSnapshot>(PendingKey);

        Assert.NotNull(entry);
        Assert.Equal("cursor-1", entry!.Value.NextCursor);
        Assert.Single(entry.Value.Items);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_NotReplacedByCachedSnapshot()
    {
        var online = new OfflineHarness();
        online.Api.GetPage = (_, _, _) => Task.FromResult(Page([RequestOf()], null));
        await online.ViewModel.InitializeAsync();

        var harness = new OfflineHarness(online.Cache, online.Clock);
        harness.Api.GetPage = (_, _, _) => Task.FromException<PagedResponse<AdminBarberRequestResponse>>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));
        await harness.Session.EnsureLoadedAsync();

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);
        Assert.True(harness.ViewModel.ShowSignInRequired);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal(1, harness.Api.Calls);
    }

    [Fact]
    public async Task InitializeAsync_Forbidden_NotReplacedByCachedSnapshot()
    {
        var online = new OfflineHarness();
        online.Api.GetPage = (_, _, _) => Task.FromResult(Page([RequestOf()], null));
        await online.ViewModel.InitializeAsync();

        var harness = new OfflineHarness(online.Cache, online.Clock);
        harness.Api.GetPage = (_, _, _) => Task.FromException<PagedResponse<AdminBarberRequestResponse>>(
            ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));
        await harness.Session.EnsureLoadedAsync();

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowForbidden);
        Assert.False(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
        Assert.True(harness.Session.IsAuthenticated);
        Assert.Equal(1, harness.Api.Calls);
    }

    [Fact]
    public async Task InitializeAsync_NotFound_NotReplacedByCachedSnapshot()
    {
        var online = new OfflineHarness();
        online.Api.GetPage = (_, _, _) => Task.FromResult(Page([RequestOf()], null));
        await online.ViewModel.InitializeAsync();

        var harness = new OfflineHarness(online.Cache, online.Clock);
        harness.Api.GetPage = (_, _, _) => Task.FromException<PagedResponse<AdminBarberRequestResponse>>(
            ApiError(HttpStatusCode.NotFound, "request.notFound"));
        await harness.Session.EnsureLoadedAsync();

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(LoadErrorText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
        Assert.True(harness.Session.IsAuthenticated);
        Assert.Equal(1, harness.Api.Calls);
    }

    [Fact]
    public async Task RefreshAsync_ForbiddenAfterCachedRestore_ClearsCachedNotice()
    {
        var harness = new OfflineHarness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page([RequestOf()], null));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Api.GetPage = (_, _, _) => Task.FromException<PagedResponse<AdminBarberRequestResponse>>(
            ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));
        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.ShowForbidden);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
    }

    [Fact]
    public async Task RefreshAsync_OnlineAfterCached_RestoresFreshDataAndRemovesNotice()
    {
        var online = new OfflineHarness();
        online.Api.GetPage = (_, _, _) => Task.FromResult(Page(
            [RequestOf(displayName: "Старый Мастер")],
            null));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);
        await offline.ViewModel.InitializeAsync();

        Assert.True(offline.ViewModel.HasOfflineNotice);

        offline.Connectivity.IsOnline = true;
        offline.Api.GetPage = (_, _, _) => Task.FromResult(Page(
            [RequestOf(displayName: "Новый Мастер")],
            null));
        await offline.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.False(offline.ViewModel.HasOfflineNotice);
        Assert.Null(offline.ViewModel.OfflineNotice);
        var item = Assert.Single(offline.ViewModel.Items);
        Assert.Equal("Новый Мастер", item.DisplayName);
        Assert.Equal(1, offline.Api.Calls);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_KeepsDirectReadAndNoNotice()
    {
        var harness = new OfflineHarness(useOffline: false);
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page(
            [RequestOf(displayName: "Прямой Мастер")],
            "cursor-1"));
        harness.Connectivity.IsOnline = false;

        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Прямой Мастер", item.DisplayName);
        Assert.True(harness.ViewModel.CanLoadMore);
        Assert.Equal(1, harness.Api.Calls);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
    }

    private static AdminBarberRequestResponse RequestOf(
        string displayName = "Игорь Мастер",
        string applicantName = "Игорь Иванов",
        string city = "Москва",
        int yearsOfExperience = 5,
        BarberRequestStatus status = BarberRequestStatus.Pending) =>
        new(
            Guid.CreateVersion7(),
            status,
            displayName,
            yearsOfExperience,
            city,
            "Стригу с 2018 года.",
            false,
            new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.Zero),
            null,
            null,
            null,
            null,
            new AdminBarberRequestApplicantResponse(
                Guid.CreateVersion7(),
                applicantName,
                "igor@example.com"));

    private static PagedResponse<AdminBarberRequestResponse> Page(
        IReadOnlyList<AdminBarberRequestResponse> items,
        string? nextCursor) =>
        new(items, nextCursor);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Цикл с мгновенной паузой: секунды расписания в тесте не тратятся.
    /// </summary>
    private static AutoRetryLoop FastRetry() =>
        new(
            static (_, _) => Task.CompletedTask,
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Собранный экран с настоящим ридером: кэш в памяти, фиксированные часы и подсказка о сети.
    /// </summary>
    private sealed class OfflineHarness
    {
        public OfflineHarness(
            InMemoryLocalCache? cache = null,
            MutableTimeProvider? clock = null,
            FakeConnectivity? connectivity = null,
            bool useOffline = true)
        {
            Clock = clock ?? new MutableTimeProvider(Now);
            Cache = cache ?? new InMemoryLocalCache(Clock);
            Connectivity = connectivity ?? new FakeConnectivity();

            Store = new FakeTokenStore
            {
                Tokens = new StoredTokens("access-1", "refresh-1"),
            };
            Session = new TokenSession(Store);

            ViewModel = useOffline
                ? new AdminRequestsViewModel(
                    Api,
                    Session,
                    Clock,
                    FastRetry(),
                    FastRetry(),
                    new OfflineReader(Cache, Connectivity, Clock))
                : new AdminRequestsViewModel(
                    Api,
                    Session,
                    Clock,
                    FastRetry(),
                    FastRetry());
        }

        public MutableTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public FakeConnectivity Connectivity { get; }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FakeAdminRequestsApi Api { get; } = new();

        public AdminRequestsViewModel ViewModel { get; }
    }

    /// <summary>
    /// Подменённый клиент заявок: страницы по фильтру и курсору.
    /// </summary>
    private sealed class FakeAdminRequestsApi : IAdminRequestsApi
    {
        public int Calls { get; private set; }

        public Func<AdminRequestListFilter, string?, int, Task<PagedResponse<AdminBarberRequestResponse>>> GetPage { get; set; } =
            (_, _, _) => Task.FromResult(Page([], null));

        public Task<PagedResponse<AdminBarberRequestResponse>> GetRequestsAsync(
            AdminRequestListFilter filter,
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            Calls++;

            return GetPage(filter, cursor, pageSize);
        }

        public Task<AdminBarberRequestResponse> GetRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не читает карточку.");

        public Task ApproveRequestAsync(Guid requestId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не одобряет заявки.");

        public Task RejectRequestAsync(
            Guid requestId,
            string reason,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не отклоняет заявки.");
    }

    /// <summary>
    /// Подменённое хранилище пары.
    /// </summary>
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

    /// <summary>
    /// Подсказка о сети, управляемая тестом.
    /// </summary>
    private sealed class FakeConnectivity : IConnectivity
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
    /// Часы, которые двигает тест: срок жизни записи проверяется без ожидания.
    /// </summary>
    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
