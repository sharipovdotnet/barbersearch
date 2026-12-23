using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Reviews.UpdateReview;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Reviews;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-чтения экрана «Мои отзывы»: снимок списка, курсор, пометка и удаление.
/// </summary>
/// <remarks>
/// Кэш в памяти и фиксированные часы: проверяется поведение экрана, а не файловая система.
/// Сетевую подсказку переключает тест, а ридер настоящий — экран не должен знать о сети сам.
/// </remarks>
public sealed class MyReviewsOfflineTests
{
    private const string ReviewsKey = "user:reviews:mine";
    private const string NetworkErrorText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InitializeAsync_Online_FirstPageWritesSnapshotUnderUserKey()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (_, _) =>
            Task.FromResult(Page([ReviewOf(text: "Первый"), ReviewOf(text: "Второй")], "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);

        var entry = await harness.Cache.ReadAsync<MyReviewsSnapshot>(ReviewsKey);

        Assert.NotNull(entry);
        Assert.Equal(ReviewsKey, CacheKeys.User("reviews:mine"));
        Assert.Equal(2, entry!.Value.Items.Count);
        Assert.Equal("cursor-1", entry.Value.NextCursor);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithSnapshot_RestoresItemsCursorAndNotice()
    {
        var online = new OfflineHarness();
        online.ReviewsApi.GetMy = (_, _) =>
            Task.FromResult(Page([ReviewOf(text: "Первый"), ReviewOf(text: "Второй")], "cursor-1"));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.Equal(2, offline.ViewModel.Items.Count);
        Assert.Equal("Первый", offline.ViewModel.Items[0].BodyText);
        Assert.True(offline.ViewModel.CanLoadMore);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), offline.ViewModel.OfflineNotice);
        Assert.False(offline.ViewModel.ShowError);
        Assert.Equal(0, offline.ReviewsApi.Calls);
    }

    [Fact]
    public async Task LoadMoreAsync_Online_AppendsPageAndRewritesSnapshot()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (cursor, _) => Task.FromResult(cursor is null
            ? Page([ReviewOf(text: "Первая"), ReviewOf(text: "Вторая")], "cursor-1")
            : Page([ReviewOf(text: "Третья")], null));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(3, harness.ViewModel.Items.Count);
        Assert.False(harness.ViewModel.CanLoadMore);

        var entry = await harness.Cache.ReadAsync<MyReviewsSnapshot>(CacheKeys.User("reviews:mine"));

        Assert.NotNull(entry);
        Assert.Equal(3, entry!.Value.Items.Count);
        Assert.Null(entry.Value.NextCursor);

        // Холодный старт без сети восстанавливает уже обе страницы и их курсор.
        harness.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(harness.Cache, harness.Clock, harness.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.Equal(3, offline.ViewModel.Items.Count);
        Assert.False(offline.ViewModel.CanLoadMore);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(0, offline.ReviewsApi.Calls);
    }

    [Fact]
    public async Task LoadMoreAsync_OfflineWithSnapshot_KeepsRowsAndShowsExistingError()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (_, _) =>
            Task.FromResult(Page([ReviewOf(text: "Первый"), ReviewOf(text: "Второй")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.ViewModel.Items.Count);
        Assert.True(harness.ViewModel.CanLoadMore);
        Assert.True(harness.ViewModel.ShowLoadMoreError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.LoadMoreError);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.ReviewsApi.Calls);

        var entry = await harness.Cache.ReadAsync<MyReviewsSnapshot>(CacheKeys.User("reviews:mine"));

        Assert.NotNull(entry);
        Assert.Equal(2, entry!.Value.Items.Count);
        Assert.Equal("cursor-1", entry.Value.NextCursor);
    }

    [Fact]
    public async Task LoadMoreAsync_OfflineWithoutSnapshot_KeepsRowsAndShowsExistingError()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf()], "cursor-1"));
        await harness.ViewModel.InitializeAsync();
        await harness.Cache.ClearUserDataAsync();

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Single(harness.ViewModel.Items);
        Assert.True(harness.ViewModel.CanLoadMore);
        Assert.True(harness.ViewModel.ShowLoadMoreError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.LoadMoreError);
        Assert.Equal(1, harness.ReviewsApi.Calls);
    }

    [Fact]
    public async Task LoadMoreAsync_RetryableServerFailure_KeepsRowsAndSnapshot()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (cursor, _) => cursor is null
            ? Task.FromResult(Page([ReviewOf(text: "Первый")], "cursor-1"))
            : Task.FromException<PagedResponse<MyReviewResponse>>(
                ApiError(HttpStatusCode.InternalServerError, "internal.database"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        // Сохранённый снимок — не следующая страница: серверный сбой догрузки её не подменяет.
        Assert.Single(harness.ViewModel.Items);
        Assert.True(harness.ViewModel.CanLoadMore);
        Assert.True(harness.ViewModel.ShowLoadMoreError);
        Assert.Equal(2, harness.ReviewsApi.Calls);

        var entry = await harness.Cache.ReadAsync<MyReviewsSnapshot>(CacheKeys.User("reviews:mine"));

        Assert.NotNull(entry);
        Assert.Single(entry!.Value.Items);
        Assert.Equal("cursor-1", entry.Value.NextCursor);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutSnapshot_ShowsPreviousNetworkError()
    {
        var harness = new OfflineHarness();
        harness.Connectivity.IsOnline = false;
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf()], null));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.ErrorMessage);
        Assert.True(harness.Session.IsAuthenticated);
        Assert.Empty(harness.ViewModel.Items);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(0, harness.ReviewsApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithExpiredSnapshot_ShowsNetworkError()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf()], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);
        var offline = new OfflineHarness(harness.Cache, harness.Clock, harness.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.True(offline.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, offline.ViewModel.ErrorMessage);
        Assert.Empty(offline.ViewModel.Items);
        Assert.False(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(0, offline.ReviewsApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_RetryableServerFailureWithSnapshot_ShowsCachedWithNotice()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (_, _) =>
            Task.FromResult(Page([ReviewOf(text: "Сохранённый")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.ReviewsApi.GetMy = (_, _) =>
            Task.FromException<PagedResponse<MyReviewResponse>>(
                ApiError(HttpStatusCode.InternalServerError, "internal.database"));

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Сохранённый", harness.ViewModel.Items[0].BodyText);
        Assert.True(harness.ViewModel.CanLoadMore);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.False(harness.ViewModel.ShowError);
    }

    [Fact]
    public async Task InitializeAsync_UnauthorizedWithSnapshot_EndsSessionWithoutUsingCache()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf(text: "Первый")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.ReviewsApi.GetMy = (_, _) =>
            Task.FromException<PagedResponse<MyReviewResponse>>(
                ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.False(harness.Session.IsAuthenticated);
        Assert.False(harness.ViewModel.IsAuthenticated);
        Assert.Empty(harness.ViewModel.Items);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_NotFoundWithSnapshot_DoesNotShowCachedData()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf(text: "Свежий")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        await harness.Cache.WriteAsync(
            CacheKeys.User("reviews:mine"),
            new MyReviewsSnapshot([ReviewOf(text: "Из кэша")], "cursor-1"));

        harness.ReviewsApi.GetMy = (_, _) =>
            Task.FromException<PagedResponse<MyReviewResponse>>(
                ApiError(HttpStatusCode.NotFound, "review.notFound"));

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        // 404 терминален: сохранённый снимок не подменяет ответ, а прежние строки остаются.
        Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Свежий", harness.ViewModel.Items[0].BodyText);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.True(harness.Session.IsAuthenticated);
    }

    [Fact]
    public async Task RefreshAsync_FreshResponseAfterCachedNotice_ClearsNotice()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (_, _) =>
            Task.FromResult(Page([ReviewOf(text: "Сохранённый")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf(text: "Свежий")], null));

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal("Свежий", harness.ViewModel.Items[0].BodyText);
        Assert.False(harness.ViewModel.CanLoadMore);
    }

    [Fact]
    public async Task InitializeAsync_OfflineEmptySnapshot_ShowsEmptyStateWithNotice()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([], null));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(harness.Cache, harness.Clock, harness.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.Empty(offline.ViewModel.Items);
        Assert.True(offline.ViewModel.ShowEmptyState);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.False(offline.ViewModel.ShowError);
        Assert.Equal(0, offline.ReviewsApi.Calls);
    }

    [Fact]
    public async Task DeleteAsync_OnlineSuccess_RewritesSnapshotWithoutDeletedReview()
    {
        var harness = new OfflineHarness();
        var deleted = ReviewOf(text: "Удаляемый");
        var kept = ReviewOf(text: "Остаётся");
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([deleted, kept], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Clock.Now = Now + TimeSpan.FromMinutes(5);

        var error = await harness.ViewModel.DeleteAsync(harness.ViewModel.Items[0]);

        Assert.Null(error);
        Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Остаётся", harness.ViewModel.Items[0].BodyText);

        var entry = await harness.Cache.ReadAsync<MyReviewsSnapshot>(CacheKeys.User("reviews:mine"));

        Assert.NotNull(entry);
        var remaining = Assert.Single(entry!.Value.Items);
        Assert.Equal(kept.Id, remaining.Id);
        Assert.Equal("cursor-1", entry.Value.NextCursor);
        Assert.Equal(harness.Clock.Now, entry.SavedAt);
        Assert.False(harness.ViewModel.HasOfflineNotice);
    }

    [Fact]
    public async Task DeleteAsync_NetworkFailure_DoesNotChangeSnapshotOrRows()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (_, _) =>
            Task.FromResult(Page([ReviewOf(text: "Первый"), ReviewOf(text: "Второй")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Clock.Now = Now + TimeSpan.FromHours(1);
        harness.ReviewsApi.Delete = _ => Task.FromException(new HttpRequestException("refused"));

        var error = await harness.ViewModel.DeleteAsync(harness.ViewModel.Items[0]);

        Assert.Equal(NetworkErrorText, error);
        Assert.Equal(2, harness.ViewModel.Items.Count);
        Assert.False(harness.ViewModel.HasOfflineNotice);

        var entry = await harness.Cache.ReadAsync<MyReviewsSnapshot>(CacheKeys.User("reviews:mine"));

        Assert.NotNull(entry);
        Assert.Equal(2, entry!.Value.Items.Count);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task DeleteAsync_Forbidden_DoesNotChangeSnapshotOrRows()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (_, _) =>
            Task.FromResult(Page([ReviewOf(text: "Первый"), ReviewOf(text: "Второй")], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Clock.Now = Now + TimeSpan.FromHours(1);
        harness.ReviewsApi.Delete = _ =>
            Task.FromException(ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        var error = await harness.ViewModel.DeleteAsync(harness.ViewModel.Items[0]);

        Assert.Equal("Удалить отзыв может только его автор.", error);
        Assert.Equal(2, harness.ViewModel.Items.Count);

        var entry = await harness.Cache.ReadAsync<MyReviewsSnapshot>(CacheKeys.User("reviews:mine"));

        Assert.NotNull(entry);
        Assert.Equal(2, entry!.Value.Items.Count);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task DeleteAsync_NotFound_RemovesRowAndRewritesSnapshot()
    {
        var harness = new OfflineHarness();
        var first = ReviewOf(text: "Первый");
        var second = ReviewOf(text: "Второй");
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([first, second], null));
        await harness.ViewModel.InitializeAsync();

        harness.ReviewsApi.Delete = _ =>
            Task.FromException(ApiError(HttpStatusCode.NotFound, "review.notFound"));

        var error = await harness.ViewModel.DeleteAsync(harness.ViewModel.Items[0]);

        // 404 на удаление — тот же успех: строка убрана, и снимок это повторяет.
        Assert.Null(error);
        Assert.Single(harness.ViewModel.Items);

        var entry = await harness.Cache.ReadAsync<MyReviewsSnapshot>(CacheKeys.User("reviews:mine"));

        Assert.NotNull(entry);
        var remaining = Assert.Single(entry!.Value.Items);
        Assert.Equal(second.Id, remaining.Id);
        Assert.Null(entry.Value.NextCursor);
    }

    [Fact]
    public async Task DeleteAsync_Offline_DoesNotChangeSnapshotOrRows()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (_, _) =>
            Task.FromResult(Page([ReviewOf(text: "Первый"), ReviewOf(text: "Второй")], null));
        await harness.ViewModel.InitializeAsync();
        harness.Connectivity.IsOnline = false;
        harness.ReviewsApi.Delete = _ => Task.FromException(new HttpRequestException("offline"));

        var error = await harness.ViewModel.DeleteAsync(harness.ViewModel.Items[0]);

        Assert.Equal(NetworkErrorText, error);
        Assert.Equal(2, harness.ViewModel.Items.Count);

        var entry = await harness.Cache.ReadAsync<MyReviewsSnapshot>(CacheKeys.User("reviews:mine"));

        Assert.NotNull(entry);
        Assert.Equal(2, entry!.Value.Items.Count);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task InitializeAsync_OfflineReaderNull_LoadsFromApiWithoutNotice()
    {
        var api = new FakeReviewsApi
        {
            GetMy = (_, _) => Task.FromResult(Page([ReviewOf(text: "Свежий")], "cursor-1")),
        };
        var viewModel = new MyReviewsViewModel(api, CreateSession());

        await viewModel.InitializeAsync();

        Assert.Single(viewModel.Items);
        Assert.Equal("Свежий", viewModel.Items[0].BodyText);
        Assert.True(viewModel.CanLoadMore);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Equal(1, api.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineReaderNull_NetworkFailure_ShowsPreviousError()
    {
        var api = new FakeReviewsApi
        {
            GetMy = (_, _) => Task.FromException<PagedResponse<MyReviewResponse>>(
                new HttpRequestException("refused")),
        };
        var viewModel = new MyReviewsViewModel(api, CreateSession());

        await viewModel.InitializeAsync();

        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkErrorText, viewModel.ErrorMessage);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.True(viewModel.IsAuthenticated);
        Assert.False(viewModel.ShowList);
    }

    [Fact]
    public async Task ApplySignedOutState_AfterCachedRestore_ClearsOfflineNotice()
    {
        var harness = new OfflineHarness();
        harness.ReviewsApi.GetMy = (_, _) => Task.FromResult(Page([ReviewOf()], "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.ViewModel.ApplySignedOutState();

        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
    }

    [Fact]
    public async Task LoadMoreAsync_AfterOfflineRestore_OnlineAppendsPageAndUpdatesSnapshot()
    {
        var online = new OfflineHarness();
        online.ReviewsApi.GetMy = (_, _) =>
            Task.FromResult(Page([ReviewOf(text: "Первая")], "cursor-1"));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        var restored = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);
        restored.ReviewsApi.GetMy = (cursor, _) => Task.FromResult(cursor is null
            ? Page([ReviewOf(text: "Первая")], "cursor-1")
            : Page([ReviewOf(text: "Вторая")], null));

        await restored.ViewModel.InitializeAsync();

        Assert.True(restored.ViewModel.HasOfflineNotice);
        Assert.True(restored.ViewModel.CanLoadMore);

        restored.Connectivity.IsOnline = true;
        await restored.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(2, restored.ViewModel.Items.Count);
        Assert.Equal("Вторая", restored.ViewModel.Items[1].BodyText);
        Assert.False(restored.ViewModel.CanLoadMore);
        Assert.True(restored.ViewModel.HasOfflineNotice);

        var entry = await online.Cache.ReadAsync<MyReviewsSnapshot>(CacheKeys.User("reviews:mine"));

        Assert.NotNull(entry);
        Assert.Equal(2, entry!.Value.Items.Count);
        Assert.Null(entry.Value.NextCursor);
    }

    private static TokenSession CreateSession() =>
        new(new FakeTokenStore
        {
            Tokens = new StoredTokens("access-1", "refresh-1"),
        });

    private static PagedResponse<MyReviewResponse> Page(
        IReadOnlyList<MyReviewResponse> items,
        string? nextCursor) =>
        new(items, nextCursor);

    private static MyReviewResponse ReviewOf(
        int rating = 5,
        string? text = "Отлично",
        bool isPublished = true,
        string barberName = "Игорь Мастер") =>
        new(
            Guid.CreateVersion7(),
            rating,
            text,
            isPublished,
            new DateTimeOffset(2026, 11, 15, 10, 30, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 15, 10, 30, 0, TimeSpan.Zero),
            new MyReviewBarberResponse(Guid.CreateVersion7(), barberName),
            new MyReviewVisitResponse(
                Guid.CreateVersion7(),
                new DateTimeOffset(2026, 11, 15, 10, 30, 0, TimeSpan.Zero),
                "UTC",
                2400m,
                "Стрижка",
                "Барбершоп «Тест»"));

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

            ViewModel = new MyReviewsViewModel(
                ReviewsApi,
                Session,
                offline: new OfflineReader(Cache, Connectivity, Clock));
        }

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public FakeConnectivity Connectivity { get; }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FakeReviewsApi ReviewsApi { get; } = new();

        public MyReviewsViewModel ViewModel { get; }
    }

    /// <summary>
    /// Подменённый клиент отзывов: страницы по курсору, правка и удаление.
    /// </summary>
    private sealed class FakeReviewsApi : IReviewsApi
    {
        public int Calls { get; private set; }

        public Func<string?, int, Task<PagedResponse<MyReviewResponse>>> GetMy { get; set; } =
            (_, _) => Task.FromResult(Page([], null));

        public Func<Guid, Task> Delete { get; set; } = _ => Task.CompletedTask;

        public Func<Guid, int, string?, Task<UpdateReviewResponse>> Update { get; set; } =
            (_, _, _) => Task.FromResult(
                new UpdateReviewResponse(true, new DateTimeOffset(2026, 11, 15, 10, 30, 0, TimeSpan.Zero)));

        public Task<Guid> CreateReviewAsync(
            Guid bookingId,
            int rating,
            string? text,
            CancellationToken cancellationToken = default,
            string? idempotencyKey = null) =>
            throw new NotSupportedException("Экран «Мои отзывы» не создаёт отзывы.");

        public Task<PagedResponse<MyReviewResponse>> GetMyReviewsAsync(
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            Calls++;

            return GetMy(cursor, pageSize);
        }

        public Task<UpdateReviewResponse> UpdateReviewAsync(
            Guid reviewId,
            int rating,
            string? text,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null) =>
            Update(reviewId, rating, text);

        public Task DeleteReviewAsync(Guid reviewId, CancellationToken cancellationToken = default, DateTimeOffset? expectedUpdatedAt = null) =>
            Delete(reviewId);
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
