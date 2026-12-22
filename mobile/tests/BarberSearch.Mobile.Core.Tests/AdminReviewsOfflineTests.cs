using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Reviews.Admin;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Admin;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-чтения очереди отзывов админки: снимок на фильтр, курсор, пометка и отказы.
/// </summary>
/// <remarks>
/// Кэш в памяти и фиксированные часы: проверяется поведение экрана, а не файловая система.
/// Сетевую подсказку переключает тест, а ридер настоящий — экран не должен знать о сети сам.
/// </remarks>
public sealed class AdminReviewsOfflineTests
{
    private const string PendingKey = "user:admin:reviews:pending";
    private const string PublishedKey = "user:admin:reviews:published";

    private const string NetworkErrorText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InitializeAsync_OnlinePending_WritesSnapshotUnderPendingFilterKey()
    {
        var harness = new OfflineHarness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page(
            [
                ReviewOf(customerName: "Анна Первая"),
                ReviewOf(customerName: "Борис Второй"),
            ],
            "cursor-1"));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(PendingKey, CacheKeys.User("admin:reviews:pending"));

        var entry = await harness.Cache.ReadAsync<AdminReviewsSnapshot>(PendingKey);

        Assert.NotNull(entry);
        Assert.Equal(Now, entry!.SavedAt);
        Assert.Equal("cursor-1", entry.Value.NextCursor);
        Assert.Collection(
            entry.Value.Items,
            item => Assert.Equal("Анна Первая", item.Customer.FullName),
            item => Assert.Equal("Борис Второй", item.Customer.FullName));
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithPendingSnapshot_RestoresItemsCursorAndNotice()
    {
        var online = new OfflineHarness();
        online.Api.GetPage = (_, _, _) => Task.FromResult(Page(
            [
                ReviewOf(customerName: "Анна Первая"),
                ReviewOf(customerName: "Борис Второй"),
            ],
            "cursor-1"));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.Collection(
            offline.ViewModel.Items,
            item => Assert.Equal("Анна П.", item.CustomerName),
            item => Assert.Equal("Борис В.", item.CustomerName));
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
        online.Api.GetPage = (_, _, _) => Task.FromResult(Page([ReviewOf()], null));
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
    public async Task InitializeAsync_OfflinePendingWithOnlyPublishedSnapshot_ShowsExistingError()
    {
        var clock = new MutableTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);
        await cache.WriteAsync(
            CacheKeys.User("admin:reviews:published"),
            new AdminReviewsSnapshot([ReviewOf()], "cursor-1"),
            CancellationToken.None);
        var connectivity = new FakeConnectivity { IsOnline = false };
        var harness = new OfflineHarness(cache, clock, connectivity);

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal(0, harness.Api.Calls);
    }

    [Fact]
    public async Task ShowPublishedAsync_OfflineWithBothSnapshots_ReadsPublishedFilterKey()
    {
        var online = new OfflineHarness();
        online.Api.GetPage = (status, _, _) => Task.FromResult(status == AdminReviewStatusFilter.Pending
            ? Page([ReviewOf(customerName: "Первый Клиент")], null)
            : Page([ReviewOf(isPublished: true, customerName: "Второй Клиент")], null));

        await online.ViewModel.InitializeAsync();
        await online.ViewModel.ShowPublishedCommand.ExecuteAsync(null);

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);

        await offline.ViewModel.InitializeAsync();
        await offline.ViewModel.ShowPublishedCommand.ExecuteAsync(null);

        Assert.True(offline.ViewModel.IsPublishedSelected);
        var item = Assert.Single(offline.ViewModel.Items);
        Assert.Equal("Второй К.", item.CustomerName);
        Assert.False(offline.ViewModel.CanLoadMore);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), offline.ViewModel.OfflineNotice);
        Assert.Equal(0, offline.Api.Calls);
        Assert.Equal(PublishedKey, CacheKeys.User("admin:reviews:published"));
    }

    [Fact]
    public async Task LoadMoreAsync_Online_AppendsPageAndRewritesSnapshot()
    {
        var harness = new OfflineHarness();
        harness.Api.GetPage = (_, cursor, _) => Task.FromResult(cursor is null
            ? Page([ReviewOf(customerName: "Первый Клиент"), ReviewOf(customerName: "Второй Клиент")], "cursor-1")
            : Page([ReviewOf(customerName: "Третий Клиент")], null));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Collection(
            harness.ViewModel.Items,
            item => Assert.Equal("Первый К.", item.CustomerName),
            item => Assert.Equal("Второй К.", item.CustomerName),
            item => Assert.Equal("Третий К.", item.CustomerName));
        Assert.False(harness.ViewModel.CanLoadMore);
        Assert.False(harness.ViewModel.HasOfflineNotice);

        var entry = await harness.Cache.ReadAsync<AdminReviewsSnapshot>(PendingKey);

        Assert.NotNull(entry);
        Assert.Null(entry!.Value.NextCursor);
        Assert.Collection(
            entry.Value.Items,
            item => Assert.Equal("Первый Клиент", item.Customer.FullName),
            item => Assert.Equal("Второй Клиент", item.Customer.FullName),
            item => Assert.Equal("Третий Клиент", item.Customer.FullName));

        // Холодный старт без сети восстанавливает уже обе страницы и их курсор.
        harness.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(harness.Cache, harness.Clock, harness.Connectivity);

        await offline.ViewModel.InitializeAsync();

        Assert.Collection(
            offline.ViewModel.Items,
            item => Assert.Equal("Первый К.", item.CustomerName),
            item => Assert.Equal("Второй К.", item.CustomerName),
            item => Assert.Equal("Третий К.", item.CustomerName));
        Assert.False(offline.ViewModel.CanLoadMore);
        Assert.True(offline.ViewModel.HasOfflineNotice);
        Assert.Equal(0, offline.Api.Calls);
    }

    [Fact]
    public async Task LoadMoreAsync_OfflineWithSnapshot_KeepsRowsAndShowsExistingError()
    {
        var harness = new OfflineHarness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page(
            [
                ReviewOf(customerName: "Первый Клиент"),
                ReviewOf(customerName: "Второй Клиент"),
            ],
            "cursor-1"));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Collection(
            harness.ViewModel.Items,
            item => Assert.Equal("Первый К.", item.CustomerName),
            item => Assert.Equal("Второй К.", item.CustomerName));
        Assert.True(harness.ViewModel.CanLoadMore);
        Assert.True(harness.ViewModel.ShowLoadMoreError);
        Assert.Equal(NetworkErrorText, harness.ViewModel.LoadMoreError);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.Api.Calls);

        var entry = await harness.Cache.ReadAsync<AdminReviewsSnapshot>(PendingKey);

        Assert.NotNull(entry);
        Assert.Equal("cursor-1", entry!.Value.NextCursor);
        Assert.Collection(
            entry.Value.Items,
            item => Assert.Equal("Первый Клиент", item.Customer.FullName),
            item => Assert.Equal("Второй Клиент", item.Customer.FullName));
    }

    [Fact]
    public async Task LoadMoreAsync_ServerFailureWithSnapshot_KeepsRowsAndShowsExistingServerText()
    {
        var harness = new OfflineHarness();
        harness.Api.GetPage = (_, cursor, _) => cursor is null
            ? Task.FromResult(Page([ReviewOf(customerName: "Первый Клиент")], "cursor-1"))
            : Task.FromException<PagedResponse<AdminReviewResponse>>(
                ApiError(HttpStatusCode.InternalServerError, "internal.database"));

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.LoadMoreCommand.ExecuteAsync(null);

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Первый К.", item.CustomerName);
        Assert.True(harness.ViewModel.CanLoadMore);
        Assert.True(harness.ViewModel.ShowLoadMoreError);
        Assert.Equal("Не удалось загрузить ещё отзывы.", harness.ViewModel.LoadMoreError);
        Assert.False(harness.ViewModel.HasOfflineNotice);

        var entry = await harness.Cache.ReadAsync<AdminReviewsSnapshot>(PendingKey);

        Assert.NotNull(entry);
        Assert.Equal("cursor-1", entry!.Value.NextCursor);
        Assert.Single(entry.Value.Items);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_NotReplacedByCachedSnapshot()
    {
        var online = new OfflineHarness();
        online.Api.GetPage = (_, _, _) => Task.FromResult(Page([ReviewOf()], null));
        await online.ViewModel.InitializeAsync();

        var harness = new OfflineHarness(online.Cache, online.Clock);
        harness.Api.GetPage = (_, _, _) => Task.FromException<PagedResponse<AdminReviewResponse>>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.Session.IsAuthenticated);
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
        online.Api.GetPage = (_, _, _) => Task.FromResult(Page([ReviewOf()], null));
        await online.ViewModel.InitializeAsync();

        var harness = new OfflineHarness(online.Cache, online.Clock);
        harness.Api.GetPage = (_, _, _) => Task.FromException<PagedResponse<AdminReviewResponse>>(
            ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowForbidden);
        Assert.False(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal(1, harness.Api.Calls);
    }

    [Fact]
    public async Task InitializeAsync_NotFound_NotReplacedByCachedSnapshot()
    {
        var online = new OfflineHarness();
        online.Api.GetPage = (_, _, _) => Task.FromResult(Page([ReviewOf()], null));
        await online.ViewModel.InitializeAsync();

        var harness = new OfflineHarness(online.Cache, online.Clock);
        harness.Api.GetPage = (_, _, _) => Task.FromException<PagedResponse<AdminReviewResponse>>(
            ApiError(HttpStatusCode.NotFound, "review.notFound"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal("Не удалось загрузить отзывы", harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
        Assert.True(harness.Session.IsAuthenticated);
        Assert.Equal(1, harness.Api.Calls);
    }

    [Fact]
    public async Task RefreshAsync_ForbiddenAfterCachedRestore_ClearsCachedNotice()
    {
        var harness = new OfflineHarness();
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page([ReviewOf()], null));
        await harness.ViewModel.InitializeAsync();

        harness.Connectivity.IsOnline = false;
        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Api.GetPage = (_, _, _) => Task.FromException<PagedResponse<AdminReviewResponse>>(
            ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));
        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.ShowForbidden);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
    }

    [Fact]
    public async Task InitializeAsync_OnlineAfterCached_RestoresFreshDataAndRemovesNotice()
    {
        var online = new OfflineHarness();
        online.Api.GetPage = (_, _, _) => Task.FromResult(Page(
            [ReviewOf(rating: 2, customerName: "Старый Клиент")],
            null));
        await online.ViewModel.InitializeAsync();

        online.Connectivity.IsOnline = false;
        var offline = new OfflineHarness(online.Cache, online.Clock, online.Connectivity);
        await offline.ViewModel.InitializeAsync();

        Assert.True(offline.ViewModel.HasOfflineNotice);

        offline.Connectivity.IsOnline = true;
        offline.Api.GetPage = (_, _, _) => Task.FromResult(Page(
            [ReviewOf(rating: 5, customerName: "Новый Клиент")],
            null));
        await offline.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.False(offline.ViewModel.HasOfflineNotice);
        Assert.Null(offline.ViewModel.OfflineNotice);
        var item = Assert.Single(offline.ViewModel.Items);
        Assert.Equal("Новый К.", item.CustomerName);
        Assert.Equal(1, offline.Api.Calls);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_KeepsDirectReadAndNoNotice()
    {
        var harness = new OfflineHarness(useOffline: false);
        harness.Api.GetPage = (_, _, _) => Task.FromResult(Page(
            [ReviewOf(customerName: "Прямой Клиент")],
            null));
        harness.Connectivity.IsOnline = false;

        await harness.ViewModel.InitializeAsync();

        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal("Прямой К.", item.CustomerName);
        Assert.Equal(1, harness.Api.Calls);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
    }

    private static AdminReviewResponse ReviewOf(
        int rating = 4,
        string? text = "Отличная стрижка",
        bool isPublished = false,
        DateTimeOffset? createdAt = null,
        string customerName = "Дмитрий Крылов",
        string barberName = "Иван Мастер",
        decimal? barberRating = 4.8m,
        int reviewsCount = 12,
        bool isVerified = true,
        bool isActive = true)
    {
        var moment = createdAt ?? Now.AddDays(-2);

        return new AdminReviewResponse(
            Guid.CreateVersion7(),
            rating,
            text,
            isPublished,
            moment,
            moment,
            new AdminReviewBarberResponse(
                Guid.CreateVersion7(),
                barberName,
                barberRating,
                reviewsCount,
                isActive,
                isVerified),
            new AdminReviewCustomerResponse(
                Guid.CreateVersion7(),
                customerName,
                "dmitry@example.com"),
            new AdminReviewVisitResponse(
                Guid.CreateVersion7(),
                new DateTimeOffset(2026, 11, 14, 22, 30, 0, TimeSpan.Zero),
                2400m,
                "Стрижка",
                "Салон «Тест»",
                "Europe/Moscow"));
    }

    private static PagedResponse<AdminReviewResponse> Page(
        IReadOnlyList<AdminReviewResponse> items,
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
                ? new AdminReviewsViewModel(
                    Api,
                    Session,
                    Clock,
                    FastRetry(),
                    FastRetry(),
                    new OfflineReader(Cache, Connectivity, Clock))
                : new AdminReviewsViewModel(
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

        public FakeAdminReviewsApi Api { get; } = new();

        public AdminReviewsViewModel ViewModel { get; }
    }

    /// <summary>
    /// Подменённый клиент админских отзывов: страницы по статусу и курсору.
    /// </summary>
    private sealed class FakeAdminReviewsApi : IAdminReviewsApi
    {
        public int Calls { get; private set; }

        public Func<AdminReviewStatusFilter, string?, int, Task<PagedResponse<AdminReviewResponse>>> GetPage { get; set; } =
            (_, _, _) => Task.FromResult(Page([], null));

        public Task<PagedResponse<AdminReviewResponse>> GetReviewsAsync(
            AdminReviewStatusFilter status,
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            Calls++;

            return GetPage(status, cursor, pageSize);
        }

        public Task<AdminReviewResponse> GetReviewAsync(
            Guid reviewId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не читает отдельную карточку.");

        public Task PublishReviewAsync(Guid reviewId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не публикует отзывы.");

        public Task HideReviewAsync(Guid reviewId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Очередь не скрывает отзывы.");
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
