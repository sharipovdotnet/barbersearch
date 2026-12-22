using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Support;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-чтения экрана «История обращений»: снимок строк и курсора, пометка,
/// догрузка и отключённый ридер.
/// </summary>
/// <remarks>
/// Кэш в памяти и фиксированные часы: проверяется поведение экрана, а не файловая система.
/// Сетевую подсказку переключает тест, а ридер настоящий — экран не должен знать о сети сам.
/// </remarks>
public sealed class SupportHistoryOfflineTests
{
    private const string HistoryKey = "user:support:history";
    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string NotFoundText = "Обращение не найдено.";
    private const string LoadFailureText = "Не удалось загрузить историю обращений.";

    private static readonly DateTimeOffset Now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid FirstId = Guid.Parse("9e400000-0000-4000-8000-0000000000c1");
    private static readonly Guid SecondId = Guid.Parse("9e400000-0000-4000-8000-0000000000c2");
    private static readonly Guid ThirdId = Guid.Parse("9e400000-0000-4000-8000-0000000000c3");

    [Fact]
    public async Task InitializeAsync_Online_FirstPageWritesSnapshotUnderUserKey()
    {
        using var harness = new OfflineHarness();
        harness.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([Summary(FirstId, "Первое"), Summary(SecondId, "Второе")], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);

        var entry = await harness.Cache.ReadAsync<SupportHistorySnapshot>(HistoryKey);

        Assert.NotNull(entry);
        Assert.Equal(HistoryKey, CacheKeys.User("support:history"));
        Assert.Collection(
            entry!.Value.Items,
            first => Assert.Equal(FirstId, first.Id),
            second => Assert.Equal(SecondId, second.Id));
        Assert.Equal("cursor-1", entry.Value.NextCursor);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithSnapshot_RestoresItemsCursorAndNotice()
    {
        using var online = new OfflineHarness();
        online.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([Summary(FirstId, "Первое"), Summary(SecondId, "Второе")], "cursor-1"));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        using var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);

        await offline.ViewModel.InitializeAsync();

        var viewModel = offline.ViewModel;

        Assert.Collection(
            viewModel.Items,
            first => Assert.Equal(FirstId, first.Id),
            second => Assert.Equal(SecondId, second.Id));
        Assert.Equal("Поддержка: Первое", viewModel.Items[0].PreviewText);
        Assert.True(viewModel.ShowList);
        Assert.True(viewModel.CanLoadMore);
        Assert.Equal("cursor-1", viewModel.NextCursor);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.False(viewModel.ShowError);
        Assert.Empty(offline.Api.RequestCursors);
    }

    [Fact]
    public async Task LoadMoreCommand_Online_AppendsPageAndRewritesSnapshot()
    {
        using var harness = new OfflineHarness();
        harness.Api.Requests = (cursor, _, _) => Task.FromResult(cursor is null
            ? SupportTestData.Page([Summary(FirstId, "Первое"), Summary(SecondId, "Второе")], "cursor-1")
            : SupportTestData.Page([Summary(ThirdId, "Третье")], null));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Collection(
            harness.ViewModel.Items,
            first => Assert.Equal(FirstId, first.Id),
            second => Assert.Equal(SecondId, second.Id),
            third => Assert.Equal(ThirdId, third.Id));
        Assert.False(harness.ViewModel.CanLoadMore);
        Assert.Collection(
            harness.Api.RequestCursors,
            first => Assert.Null(first),
            second => Assert.Equal("cursor-1", second));

        var entry = await harness.Cache.ReadAsync<SupportHistorySnapshot>(HistoryKey);

        Assert.NotNull(entry);
        Assert.Collection(
            entry!.Value.Items,
            first => Assert.Equal(FirstId, first.Id),
            second => Assert.Equal(SecondId, second.Id),
            third => Assert.Equal(ThirdId, third.Id));
        Assert.Null(entry.Value.NextCursor);

        // Холодный старт без сети восстанавливает уже обе страницы и их курсор.
        harness.Connectivity.IsOnline = false;
        using var offline = new OfflineHarness(harness.Cache, harness.Clock, harness.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.Collection(
            offline.ViewModel.Items,
            first => Assert.Equal(FirstId, first.Id),
            second => Assert.Equal(SecondId, second.Id),
            third => Assert.Equal(ThirdId, third.Id));
        Assert.False(offline.ViewModel.CanLoadMore);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Empty(offline.Api.RequestCursors);
    }

    [Fact]
    public async Task LoadMoreCommand_OfflineWithSnapshot_KeepsRowsAndShowsExistingError()
    {
        using var harness = new OfflineHarness();
        harness.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([Summary(FirstId, "Первое"), Summary(SecondId, "Второе")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Clock.Now = Now + TimeSpan.FromMinutes(5);
        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.Collection(
            viewModel.Items,
            first => Assert.Equal(FirstId, first.Id),
            second => Assert.Equal(SecondId, second.Id));
        Assert.True(viewModel.CanLoadMore);
        Assert.Equal("cursor-1", viewModel.NextCursor);
        Assert.True(viewModel.ShowLoadMoreError);
        Assert.Equal(NetworkText, viewModel.LoadMoreError);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Single(harness.Api.RequestCursors);

        var entry = await harness.Cache.ReadAsync<SupportHistorySnapshot>(HistoryKey);

        Assert.NotNull(entry);
        Assert.Collection(
            entry!.Value.Items,
            first => Assert.Equal(FirstId, first.Id),
            second => Assert.Equal(SecondId, second.Id));
        Assert.Equal("cursor-1", entry.Value.NextCursor);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task LoadMoreCommand_OfflineAfterCachedRestore_KeepsRowsAndShowsExistingError()
    {
        using var online = new OfflineHarness();
        online.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([Summary(FirstId, "Первое"), Summary(SecondId, "Второе")], "cursor-1"));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        using var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);
        await offline.ViewModel.InitializeAsync();

        offline.Clock.Now = Now + TimeSpan.FromMinutes(5);
        await offline.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var viewModel = offline.ViewModel;

        Assert.Collection(
            viewModel.Items,
            first => Assert.Equal(FirstId, first.Id),
            second => Assert.Equal(SecondId, second.Id));
        Assert.True(viewModel.CanLoadMore);
        Assert.Equal("cursor-1", viewModel.NextCursor);
        Assert.True(viewModel.ShowLoadMoreError);
        Assert.Equal(NetworkText, viewModel.LoadMoreError);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.Empty(offline.Api.RequestCursors);
    }

    [Fact]
    public async Task LoadMoreCommand_RetryableServerFailure_KeepsRowsAndSnapshotWithPreviousError()
    {
        using var harness = new OfflineHarness();
        harness.Api.Requests = (cursor, _, _) => cursor is null
            ? Task.FromResult(SupportTestData.Page([Summary(FirstId, "Первое")], "cursor-1"))
            : Task.FromException<PagedResponse<SupportRequestSummaryResponse>>(
                SupportTestData.ApiError(HttpStatusCode.InternalServerError));
        await harness.ViewModel.InitializeAsync();

        harness.Clock.Now = Now + TimeSpan.FromMinutes(5);
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        var item = Assert.Single(viewModel.Items);
        Assert.Equal(FirstId, item.Id);
        Assert.True(viewModel.CanLoadMore);
        Assert.True(viewModel.ShowLoadMoreError);
        Assert.Equal(LoadFailureText, viewModel.LoadMoreError);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Collection(
            harness.Api.RequestCursors,
            first => Assert.Null(first),
            second => Assert.Equal("cursor-1", second));

        var entry = await harness.Cache.ReadAsync<SupportHistorySnapshot>(HistoryKey);

        Assert.NotNull(entry);
        var cached = Assert.Single(entry!.Value.Items);
        Assert.Equal(FirstId, cached.Id);
        Assert.Equal("cursor-1", entry.Value.NextCursor);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutSnapshot_ShowsPreviousNetworkError()
    {
        using var harness = new OfflineHarness();
        harness.Connectivity.IsOnline = false;
        harness.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([Summary(FirstId, "Первое")], null));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkText, viewModel.LoadError);
        Assert.True(harness.Session.IsAuthenticated);
        Assert.Empty(viewModel.Items);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Empty(harness.Api.RequestCursors);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithExpiredSnapshot_ShowsNetworkError()
    {
        using var harness = new OfflineHarness();
        harness.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([Summary(FirstId, "Первое")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);
        using var offline = new OfflineHarness(harness.Cache, harness.Clock, harness.Connectivity);

        await offline.ViewModel.InitializeAsync();

        var viewModel = offline.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkText, viewModel.LoadError);
        Assert.Empty(viewModel.Items);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Empty(offline.Api.RequestCursors);
    }

    [Fact]
    public async Task InitializeAsync_RetryableServerFailureWithSnapshot_ShowsCachedWithNotice()
    {
        using var harness = new OfflineHarness();
        harness.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([Summary(FirstId, "Сохранённое")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Api.Requests = (_, _, _) => Task.FromException<PagedResponse<SupportRequestSummaryResponse>>(
            SupportTestData.ApiError(HttpStatusCode.InternalServerError));
        harness.Clock.Now = Now + TimeSpan.FromMinutes(5);

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(viewModel.Items);

        Assert.Equal(FirstId, item.Id);
        Assert.True(viewModel.CanLoadMore);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), viewModel.OfflineNotice);
        Assert.False(viewModel.ShowError);
    }

    [Fact]
    public async Task InitializeAsync_UnauthorizedWithSnapshot_EndsSessionWithoutUsingCache()
    {
        using var harness = new OfflineHarness();
        harness.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([Summary(FirstId, "Первое")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Api.Requests = (_, _, _) => Task.FromException<PagedResponse<SupportRequestSummaryResponse>>(
            SupportTestData.ApiError(HttpStatusCode.Unauthorized));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.False(harness.Session.IsAuthenticated);
        Assert.False(viewModel.IsSignedIn);
        Assert.True(viewModel.IsSessionExpired);
        Assert.True(viewModel.ShowGate);
        Assert.Empty(viewModel.Items);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Collection(
            harness.Api.RequestCursors,
            first => Assert.Null(first),
            second => Assert.Null(second));
    }

    [Fact]
    public async Task InitializeAsync_NotFoundWithSnapshot_ShowsNotFoundWithoutUsingCache()
    {
        using var online = new OfflineHarness();
        online.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([Summary(FirstId, "Из кэша")], "cursor-1"));
        await online.ViewModel.InitializeAsync();

        using var second = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);
        second.Api.Requests = (_, _, _) => Task.FromException<PagedResponse<SupportRequestSummaryResponse>>(
            SupportTestData.ApiError(HttpStatusCode.NotFound));

        await second.ViewModel.InitializeAsync();

        var viewModel = second.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.Equal(NotFoundText, viewModel.LoadError);
        Assert.Empty(viewModel.Items);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.True(second.Session.IsAuthenticated);
        Assert.Single(second.Api.RequestCursors);
        Assert.Null(second.Api.RequestCursors[0]);
    }

    [Fact]
    public async Task InitializeAsync_FreshResponseAfterCachedNotice_ClearsNotice()
    {
        using var harness = new OfflineHarness();
        harness.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([Summary(FirstId, "Сохранённое")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([Summary(SecondId, "Свежее")], null));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;
        var item = Assert.Single(viewModel.Items);

        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(SecondId, item.Id);
        Assert.False(viewModel.CanLoadMore);
    }

    [Fact]
    public async Task InitializeAsync_OfflineEmptySnapshot_ShowsEmptyStateWithNotice()
    {
        using var online = new OfflineHarness();
        online.Api.Requests = (_, _, _) => Task.FromResult(SupportTestData.Page([], null));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        using var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);

        await offline.ViewModel.InitializeAsync();

        var viewModel = offline.ViewModel;

        Assert.Empty(viewModel.Items);
        Assert.True(viewModel.ShowEmptyState);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.False(viewModel.ShowError);
        Assert.Empty(offline.Api.RequestCursors);
    }

    [Fact]
    public async Task ApplySignedOutState_AfterCachedRestore_ClearsOfflineNotice()
    {
        using var online = new OfflineHarness();
        online.Api.Requests = (_, _, _) => Task.FromResult(
            SupportTestData.Page([Summary(FirstId, "Первое")], "cursor-1"));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        using var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);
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
        var api = new FakeSupportApi
        {
            Requests = (_, _, _) => Task.FromResult(
                SupportTestData.Page([Summary(FirstId, "Свежее")], "cursor-1")),
        };
        using var session = CreateSession();
        var viewModel = new SupportHistoryViewModel(api, session);

        await viewModel.InitializeAsync();

        var item = Assert.Single(viewModel.Items);

        Assert.Equal(FirstId, item.Id);
        Assert.True(viewModel.CanLoadMore);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Single(api.RequestCursors);
    }

    [Fact]
    public async Task InitializeAsync_OfflineReaderNull_NetworkFailure_ShowsPreviousError()
    {
        var api = new FakeSupportApi
        {
            Requests = (_, _, _) => Task.FromException<PagedResponse<SupportRequestSummaryResponse>>(
                new HttpRequestException("refused")),
        };
        using var session = CreateSession();
        var viewModel = new SupportHistoryViewModel(api, session);

        await viewModel.InitializeAsync();

        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkText, viewModel.LoadError);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.True(viewModel.IsSignedIn);
        Assert.False(viewModel.ShowList);
        Assert.Empty(viewModel.Items);
    }

    private static SupportRequestSummaryResponse Summary(Guid id, string preview) =>
        SupportTestData.Summary(id, preview: preview);

    private static TokenSession CreateSession() =>
        new(new FakeSupportTokenStore
        {
            Tokens = new StoredTokens("access-history-offline", "refresh-history-offline"),
        });

    /// <summary>
    /// Собранный экран с настоящим ридером: кэш в памяти, фиксированные часы и подсказка о сети.
    /// </summary>
    private sealed class OfflineHarness : IDisposable
    {
        public OfflineHarness(
            InMemoryLocalCache? cache = null,
            FixedClock? clock = null,
            ToggleConnectivity? connectivity = null)
        {
            Clock = clock ?? new FixedClock(Now);
            Cache = cache ?? new InMemoryLocalCache(Clock);
            Connectivity = connectivity ?? new ToggleConnectivity();

            Store = new FakeSupportTokenStore
            {
                Tokens = new StoredTokens("access-history-offline", "refresh-history-offline"),
            };
            Session = new TokenSession(Store);

            ViewModel = new SupportHistoryViewModel(
                Api,
                Session,
                offline: new OfflineReader(Cache, Connectivity, Clock));
        }

        public FakeSupportApi Api { get; } = new();

        public FakeSupportTokenStore Store { get; }

        public FixedClock Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public ToggleConnectivity Connectivity { get; }

        public TokenSession Session { get; }

        public SupportHistoryViewModel ViewModel { get; }

        public void Dispose() => Session.Dispose();
    }

    /// <summary>
    /// Сетевая подсказка, которой управляет тест.
    /// </summary>
    private sealed class ToggleConnectivity : IConnectivity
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
    /// Часы, которые тест может перевести вперёд, чтобы проверить срок жизни записи.
    /// </summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
