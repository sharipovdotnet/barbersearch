using System.Net;
using BarberSearch.Contracts.BarberProfiles.Admin;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Common;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Admin;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-чтения очереди мастеров: снимок фильтра, курсор, пометка и ошибки.
/// </summary>
/// <remarks>
/// Кэш в памяти и фиксированные часы: проверяется поведение экрана, а не файловая система.
/// Сетевую подсказку переключает тест, а ридер настоящий — экран не должен знать о сети сам.
/// </remarks>
public sealed class AdminMastersOfflineTests
{
    private const string NetworkErrorText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string LoadMoreErrorText = "Не удалось загрузить ещё мастеров.";

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InitializeAsync_Online_FirstPageWritesSnapshotUnderFilterKey()
    {
        var harness = new OfflineHarness();
        harness.MastersApi.GetPage = (_, _, _) => Task.FromResult(
            Page([MasterOf(displayName: "Первый"), MasterOf(displayName: "Второй")], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.True(harness.ViewModel.HasUpdatedAt);
        Assert.Collection(
            harness.ViewModel.Items,
            first => Assert.Equal("Первый", first.DisplayName),
            second => Assert.Equal("Второй", second.DisplayName));

        var entry = await harness.Cache.ReadAsync<AdminMastersSnapshot>(
            CacheKeys.User("admin:masters:pending"));

        Assert.Equal("user:admin:masters:pending", CacheKeys.User("admin:masters:pending"));
        Assert.NotNull(entry);
        Assert.Equal("cursor-1", entry!.Value.NextCursor);
        Assert.Equal(Now, entry!.SavedAt);
        Assert.Collection(
            entry!.Value.Items,
            first => Assert.Equal("Первый", first.DisplayName),
            second => Assert.Equal("Второй", second.DisplayName));

        // Снимок принадлежит только своему фильтру: соседние статусы пусты.
        Assert.Null(await harness.Cache.ReadAsync<AdminMastersSnapshot>(
            CacheKeys.User("admin:masters:all")));
        Assert.Null(await harness.Cache.ReadAsync<AdminMastersSnapshot>(
            CacheKeys.User("admin:masters:hidden")));
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithSnapshot_RestoresItemsCursorAndNotice()
    {
        var online = new OfflineHarness();
        online.MastersApi.GetPage = (_, _, _) => Task.FromResult(
            Page([MasterOf(displayName: "Первый"), MasterOf(displayName: "Второй")], "cursor-1"));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.Collection(
            offline.ViewModel.Items,
            first => Assert.Equal("Первый", first.DisplayName),
            second => Assert.Equal("Второй", second.DisplayName));
        Assert.True(offline.ViewModel.CanLoadMore);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), offline.ViewModel.OfflineNotice);
        Assert.False(offline.ViewModel.ShowError);
        Assert.Equal(0, offline.MastersApi.Calls);
    }

    [Fact]
    public async Task ShowAllAsync_Offline_RestoresOnlyThatFiltersSnapshot()
    {
        var online = new OfflineHarness();
        online.MastersApi.GetPage = (filter, _, _) => Task.FromResult(filter == AdminMasterFilter.All
            ? Page([MasterOf(displayName: "Из «Все»")], "all-cursor")
            : Page([MasterOf(displayName: "Из «На проверке»")], "pending-cursor"));

        await online.ViewModel.InitializeAsync();
        await online.ViewModel.ShowAllCommand.ExecuteAsync(null);

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.True(offline.ViewModel.IsPendingSelected);
        Assert.Equal(
            "Из «На проверке»",
            Assert.Single(offline.ViewModel.Items).DisplayName);
        Assert.True(offline.ViewModel.CanLoadMore);
        Assert.True(offline.ViewModel.HasOfflineNotice);

        await offline.ViewModel.ShowAllCommand.ExecuteAsync(null);

        Assert.True(offline.ViewModel.IsAllSelected);
        Assert.Equal("Из «Все»", Assert.Single(offline.ViewModel.Items).DisplayName);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.False(offline.ViewModel.ShowError);

        await offline.ViewModel.ShowHiddenCommand.ExecuteAsync(null);

        Assert.True(offline.ViewModel.IsHiddenSelected);
        Assert.Empty(offline.ViewModel.Items);
        Assert.True(offline.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, offline.ViewModel.ErrorMessage);
        Assert.False(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(0, offline.MastersApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutSnapshot_ShowsPreviousNetworkError()
    {
        var harness = new OfflineHarness();
        harness.Connectivity.IsOnline = false;
        harness.MastersApi.GetPage = (_, _, _) => Task.FromResult(Page([MasterOf()], null));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.ErrorMessage);
        Assert.True(harness.Session.IsAuthenticated);
        Assert.Empty(harness.ViewModel.Items);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(0, harness.MastersApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithExpiredSnapshot_ShowsNetworkError()
    {
        var harness = new OfflineHarness();
        harness.MastersApi.GetPage = (_, _, _) =>
            Task.FromResult(Page([MasterOf()], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);
        var offline = new OfflineHarness(harness.Cache, harness.Clock, harness.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.True(offline.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, offline.ViewModel.ErrorMessage);
        Assert.Empty(offline.ViewModel.Items);
        Assert.False(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(0, offline.MastersApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineEmptySnapshot_ShowsEmptyStateWithNotice()
    {
        var harness = new OfflineHarness();
        harness.MastersApi.GetPage = (_, _, _) => Task.FromResult(Page([], null));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(harness.Cache, harness.Clock, harness.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.Empty(offline.ViewModel.Items);
        Assert.True(offline.ViewModel.ShowEmptyState);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.False(offline.ViewModel.ShowError);
        Assert.Equal(0, offline.MastersApi.Calls);
    }

    [Fact]
    public async Task RefreshAsync_ServerFailureWithSnapshot_ShowsCachedWithNotice()
    {
        var harness = new OfflineHarness();
        harness.MastersApi.GetPage = (_, _, _) =>
            Task.FromResult(Page([MasterOf(displayName: "Сохранённый")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.MastersApi.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminBarberResponse>>(
                ApiError(HttpStatusCode.InternalServerError, "internal.database"));

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal("Сохранённый", Assert.Single(harness.ViewModel.Items).DisplayName);
        Assert.True(harness.ViewModel.CanLoadMore);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
    }

    [Fact]
    public async Task RefreshAsync_FreshResponseAfterCachedNotice_ClearsNotice()
    {
        var online = new OfflineHarness();
        online.MastersApi.GetPage = (_, _, _) =>
            Task.FromResult(Page([MasterOf(displayName: "Сохранённый")], "cursor-1"));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);
        await offline.ViewModel.InitializeAsync();

        Assert.True(offline.ViewModel.HasOfflineNotice);

        offline.Connectivity.IsOnline = true;
        offline.MastersApi.GetPage = (_, _, _) =>
            Task.FromResult(Page([MasterOf(displayName: "Свежий")], null));

        await offline.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.False(offline.ViewModel.HasOfflineNotice);
        Assert.Null(offline.ViewModel.OfflineNotice);
        Assert.Equal("Свежий", Assert.Single(offline.ViewModel.Items).DisplayName);
        Assert.False(offline.ViewModel.CanLoadMore);
    }

    [Fact]
    public async Task RefreshAsync_UnauthorizedWithSnapshot_EndsSessionWithoutUsingCache()
    {
        var harness = new OfflineHarness();
        harness.MastersApi.GetPage = (_, _, _) =>
            Task.FromResult(Page([MasterOf()], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.MastersApi.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminBarberResponse>>(
                ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.False(harness.Session.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowSignInRequired);
        Assert.Empty(harness.ViewModel.Items);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
    }

    [Fact]
    public async Task RefreshAsync_ForbiddenWithSnapshot_ShowsForbiddenWithoutCachedRows()
    {
        var harness = new OfflineHarness();
        harness.MastersApi.GetPage = (_, _, _) =>
            Task.FromResult(Page([MasterOf()], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.MastersApi.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminBarberResponse>>(
                ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.True(harness.Session.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowForbidden);
        Assert.Empty(harness.ViewModel.Items);
        Assert.False(harness.ViewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task RefreshAsync_NotFoundWithSnapshot_KeepsRowsAndDoesNotUseCache()
    {
        var harness = new OfflineHarness();
        harness.MastersApi.GetPage = (_, _, _) =>
            Task.FromResult(Page([MasterOf(displayName: "Свежий")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        await harness.Cache.WriteAsync(
            CacheKeys.User("admin:masters:pending"),
            new AdminMastersSnapshot([MasterOf(displayName: "Из кэша")], "cursor-1"));

        harness.MastersApi.GetPage = (_, _, _) =>
            Task.FromException<PagedResponse<AdminBarberResponse>>(
                ApiError(HttpStatusCode.NotFound, "barber.notFound"));

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        // 404 терминален: сохранённый снимок не подменяет ответ, а прежние строки остаются.
        Assert.Equal("Свежий", Assert.Single(harness.ViewModel.Items).DisplayName);
        Assert.False(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.True(harness.Session.IsAuthenticated);
    }

    [Fact]
    public async Task LoadMoreAsync_Online_AppendsPageAndRewritesSnapshot()
    {
        var harness = new OfflineHarness();
        harness.MastersApi.GetPage = (_, cursor, _) => Task.FromResult(cursor is null
            ? Page([MasterOf(displayName: "Первая"), MasterOf(displayName: "Вторая")], "cursor-1")
            : Page([MasterOf(displayName: "Третья")], null));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Collection(
            harness.ViewModel.Items,
            first => Assert.Equal("Первая", first.DisplayName),
            second => Assert.Equal("Вторая", second.DisplayName),
            third => Assert.Equal("Третья", third.DisplayName));
        Assert.False(harness.ViewModel.CanLoadMore);

        var entry = await harness.Cache.ReadAsync<AdminMastersSnapshot>(
            CacheKeys.User("admin:masters:pending"));

        Assert.NotNull(entry);
        Assert.Null(entry!.Value.NextCursor);
        Assert.Collection(
            entry!.Value.Items,
            first => Assert.Equal("Первая", first.DisplayName),
            second => Assert.Equal("Вторая", second.DisplayName),
            third => Assert.Equal("Третья", third.DisplayName));

        // Холодный старт без сети восстанавливает уже обе страницы и конец списка.
        harness.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(harness.Cache, harness.Clock, harness.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.Collection(
            offline.ViewModel.Items,
            first => Assert.Equal("Первая", first.DisplayName),
            second => Assert.Equal("Вторая", second.DisplayName),
            third => Assert.Equal("Третья", third.DisplayName));
        Assert.False(offline.ViewModel.CanLoadMore);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(0, offline.MastersApi.Calls);
    }

    [Fact]
    public async Task LoadMoreAsync_OfflineWithSnapshot_KeepsRowsAndShowsExistingError()
    {
        var harness = new OfflineHarness();
        harness.MastersApi.GetPage = (_, _, _) => Task.FromResult(
            Page([MasterOf(displayName: "Первый"), MasterOf(displayName: "Второй")], "cursor-1"));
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
        Assert.Equal(1, harness.MastersApi.Calls);

        var entry = await harness.Cache.ReadAsync<AdminMastersSnapshot>(
            CacheKeys.User("admin:masters:pending"));

        Assert.NotNull(entry);
        Assert.Equal("cursor-1", entry!.Value.NextCursor);
        Assert.Collection(
            entry!.Value.Items,
            first => Assert.Equal("Первый", first.DisplayName),
            second => Assert.Equal("Второй", second.DisplayName));
    }

    [Fact]
    public async Task LoadMoreAsync_OfflineWithoutSnapshot_KeepsRowsAndShowsExistingError()
    {
        var harness = new OfflineHarness();
        harness.MastersApi.GetPage = (_, _, _) =>
            Task.FromResult(Page([MasterOf(displayName: "Первый")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();
        await harness.Cache.ClearUserDataAsync();

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal("Первый", Assert.Single(harness.ViewModel.Items).DisplayName);
        Assert.True(harness.ViewModel.CanLoadMore);
        Assert.True(harness.ViewModel.ShowLoadMoreError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.LoadMoreError);
        Assert.Equal(1, harness.MastersApi.Calls);
    }

    [Fact]
    public async Task LoadMoreAsync_OfflineAfterCachedRestore_KeepsRowsCursorAndNotice()
    {
        var online = new OfflineHarness();
        online.MastersApi.GetPage = (_, _, _) => Task.FromResult(
            Page([MasterOf(displayName: "Первый"), MasterOf(displayName: "Второй")], "cursor-1"));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);
        await offline.ViewModel.InitializeAsync();

        await offline.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Collection(
            offline.ViewModel.Items,
            first => Assert.Equal("Первый", first.DisplayName),
            second => Assert.Equal("Второй", second.DisplayName));
        Assert.True(offline.ViewModel.CanLoadMore);
        Assert.True(offline.ViewModel.ShowLoadMoreError);
        Assert.Equal(NetworkErrorText, offline.ViewModel.LoadMoreError);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(0, offline.MastersApi.Calls);
    }

    [Fact]
    public async Task LoadMoreAsync_RetryableServerFailure_KeepsRowsAndSnapshot()
    {
        var harness = new OfflineHarness();
        harness.MastersApi.GetPage = (_, cursor, _) => cursor is null
            ? Task.FromResult(Page([MasterOf(displayName: "Первый")], "cursor-1"))
            : Task.FromException<PagedResponse<AdminBarberResponse>>(
                ApiError(HttpStatusCode.InternalServerError, "internal.database"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        // Сохранённый снимок — не следующая страница: серверный сбой догрузки её не подменяет.
        Assert.Equal("Первый", Assert.Single(harness.ViewModel.Items).DisplayName);
        Assert.True(harness.ViewModel.CanLoadMore);
        Assert.True(harness.ViewModel.ShowLoadMoreError);
        Assert.Equal(LoadMoreErrorText, harness.ViewModel.LoadMoreError);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(2, harness.MastersApi.Calls);

        var entry = await harness.Cache.ReadAsync<AdminMastersSnapshot>(
            CacheKeys.User("admin:masters:pending"));

        Assert.NotNull(entry);
        Assert.Equal("cursor-1", entry!.Value.NextCursor);
        Assert.Equal("Первый", Assert.Single(entry!.Value.Items).DisplayName);
    }

    [Fact]
    public async Task ApplySignedOutState_AfterCachedRestore_ClearsOfflineNotice()
    {
        var online = new OfflineHarness();
        online.MastersApi.GetPage = (_, _, _) =>
            Task.FromResult(Page([MasterOf()], "cursor-1"));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);
        await offline.ViewModel.InitializeAsync();

        Assert.True(offline.ViewModel.HasOfflineNotice);

        offline.ViewModel.ApplySignedOutState();

        Assert.False(offline.ViewModel.HasOfflineNotice);
        Assert.Null(offline.ViewModel.OfflineNotice);
        Assert.Empty(offline.ViewModel.Items);
    }

    [Fact]
    public async Task InitializeAsync_OfflineReaderNull_LoadsFromApiWithoutNotice()
    {
        var api = new FakeAdminMastersApi
        {
            GetPage = (_, _, _) =>
                Task.FromResult(Page([MasterOf(displayName: "Свежий")], "cursor-1")),
        };
        var session = CreateSession();
        var viewModel = new AdminMastersViewModel(
            api,
            ApiOptions,
            session,
            TimeProvider.System);

        await viewModel.InitializeAsync();

        Assert.Equal("Свежий", Assert.Single(viewModel.Items).DisplayName);
        Assert.True(viewModel.CanLoadMore);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.True(session.IsAuthenticated);
        Assert.Equal(1, api.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineReaderNull_NetworkFailure_ShowsPreviousError()
    {
        var api = new FakeAdminMastersApi
        {
            GetPage = (_, _, _) => Task.FromException<PagedResponse<AdminBarberResponse>>(
                new HttpRequestException("refused")),
        };
        var session = CreateSession();
        var viewModel = new AdminMastersViewModel(
            api,
            ApiOptions,
            session,
            TimeProvider.System);

        await viewModel.InitializeAsync();

        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkErrorText, viewModel.ErrorMessage);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.True(session.IsAuthenticated);
        Assert.Equal(1, api.Calls);
    }

    private static readonly BarberSearchApiOptions ApiOptions =
        BarberSearchApiOptions.FromBaseAddress("http://localhost:5243");

    private static TokenSession CreateSession()
    {
        var session = new TokenSession(new FakeTokenStore
        {
            Tokens = new StoredTokens("access-1", "refresh-1"),
        });

        session.EnsureLoadedAsync().GetAwaiter().GetResult();

        return session;
    }

    private static PagedResponse<AdminBarberResponse> Page(
        IReadOnlyList<AdminBarberResponse> items,
        string? nextCursor) =>
        new(items, nextCursor);

    private static AdminBarberResponse MasterOf(string displayName = "Иван Мастер") =>
        new(
            Guid.CreateVersion7(),
            displayName,
            "ivan@example.com",
            Grade.MiddleBarber,
            4.8m,
            12,
            true,
            false,
            new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 15, 12, 30, 0, TimeSpan.Zero),
            null,
            false,
            PhotoModerationStatus.Approved);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Собранный экран с настоящим ридером: кэш в памяти, фиксированные часы и подсказка о сети.
    /// </summary>
    private sealed class OfflineHarness
    {
        public OfflineHarness(
            InMemoryLocalCache? cache = null,
            FixedTimeProvider? clock = null,
            FakeConnectivity? connectivity = null)
        {
            Clock = clock ?? new FixedTimeProvider(Now);
            Cache = cache ?? new InMemoryLocalCache(Clock);
            Connectivity = connectivity ?? new FakeConnectivity();

            Store = new FakeTokenStore
            {
                Tokens = new StoredTokens("access-1", "refresh-1"),
            };
            Session = new TokenSession(Store);
            Session.EnsureLoadedAsync().GetAwaiter().GetResult();

            ViewModel = new AdminMastersViewModel(
                MastersApi,
                ApiOptions,
                Session,
                Clock,
                offline: new OfflineReader(Cache, Connectivity, Clock));
        }

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public FakeConnectivity Connectivity { get; }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FakeAdminMastersApi MastersApi { get; } = new();

        public AdminMastersViewModel ViewModel { get; }
    }

    /// <summary>
    /// Подменённый клиент мастеров: страницы по фильтру и курсору.
    /// </summary>
    private sealed class FakeAdminMastersApi : IAdminMastersApi
    {
        public int Calls { get; private set; }

        public Func<AdminMasterFilter, string?, int, Task<PagedResponse<AdminBarberResponse>>> GetPage { get; set; } =
            (_, _, _) => Task.FromResult(Page([], null));

        public Task<PagedResponse<AdminBarberResponse>> GetMastersAsync(
            AdminMasterFilter filter,
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            Calls++;

            return GetPage(filter, cursor, pageSize);
        }

        public Task<AdminBarberDetailResponse> GetMasterAsync(
            Guid masterId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Список не читает карточку мастера.");

        public Task VerifyMasterAsync(Guid barberProfileId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Список не подтверждает профили.");

        public Task UnverifyMasterAsync(Guid barberProfileId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Список не снимает подтверждение.");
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
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
