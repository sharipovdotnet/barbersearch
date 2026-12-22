using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Notifications;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Офлайн-чтение инбокса уведомлений мастера: снимок страниц с курсором, общий счётчик
/// непрочитанных, пометка о сохранённых данных и неизменные отметки прочтения.
/// </summary>
/// <remarks>
/// Проверки идут через настоящие <see cref="OfflineReader"/> и <see cref="InMemoryLocalCache"/>:
/// так же, как на устройстве, только без файла и платформы. Циклы повтора подключены с
/// воротами, поэтому упавшее чтение не начинает бесконечно долбить подменённый API.
/// </remarks>
public sealed class BarberNotificationsOfflineTests
{
    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    private const string SessionExpiredText = "Сеанс истёк. Войдите заново.";

    private const string NotificationsResource = "barber-notifications";

    [Fact]
    public async Task ActivateAsync_OnlineFirstPage_WritesSnapshotAndUnreadCountUnderSharedKeys()
    {
        using var harness = new Harness();
        ArrangeFirstPage(harness);

        var viewModel = harness.NewViewModel();

        await viewModel.ActivateAsync();

        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);

        var snapshot = Assert.IsType<CacheEntry<BarberNotificationsSnapshot>>(
            await harness.Cache.ReadAsync<BarberNotificationsSnapshot>(
                CacheKeys.User(NotificationsResource)));

        Assert.Equal("cursor-2", snapshot.Value.NextCursor);
        Assert.Collection(
            snapshot.Value.Items,
            first => Assert.Equal(BarberCabinetData.NotificationId, first.Id),
            second => Assert.Equal(BarberCabinetData.SecondNotificationId, second.Id));

        var count = Assert.IsType<CacheEntry<int>>(
            await harness.Cache.ReadAsync<int>(
                CacheKeys.User(CacheKeys.BarberNotificationsUnread)));

        Assert.Equal(5, count.Value);
    }

    [Fact]
    public async Task ActivateAsync_OfflineWithSnapshot_RestoresItemsCursorCountAndNotice()
    {
        using var harness = new Harness();
        ArrangeFirstPage(harness);

        var online = harness.NewViewModel();

        await online.ActivateAsync();

        harness.Connectivity.IsOnline = false;

        var offline = harness.NewViewModel();

        await offline.ActivateAsync();

        Assert.Collection(
            offline.Items,
            first => Assert.True(first.IsUnread),
            second => Assert.False(second.IsUnread));
        Assert.True(offline.ShowContent);
        Assert.True(offline.HasMore);
        Assert.True(offline.CanLoadMore);
        Assert.Equal(5, offline.UnreadCount);
        Assert.True(offline.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(BarberCabinetFixtures.Now), offline.OfflineNotice);

        // Офлайн ни одного запроса не делает: и строки, и счётчик пришли из кэша.
        Assert.Single(harness.Api.PageRequests);
        Assert.Equal(1, harness.Api.UnreadCalls);
    }

    [Fact]
    public async Task ActivateAsync_OfflineWithoutCache_ShowsPreviousErrorWithoutCallingApi()
    {
        using var harness = new Harness(online: false);

        var viewModel = harness.NewViewModel();

        await viewModel.ActivateAsync();

        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.True(viewModel.ShowError);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Empty(harness.Api.PageRequests);
        Assert.Equal(0, harness.Api.UnreadCalls);
    }

    [Fact]
    public async Task ActivateAsync_NotFoundWithCache_DoesNotReplaceCacheAndShowsEmptyState()
    {
        using var harness = new Harness();
        ArrangeFirstPage(harness);

        var online = harness.NewViewModel();

        await online.ActivateAsync();

        harness.Api.Page = _ => Task.FromException<PagedResponse<BarberNotificationResponse>>(
            BarberCabinetApiError.Create(HttpStatusCode.NotFound, "notification.notFound"));

        var reopened = harness.NewViewModel();

        await reopened.ActivateAsync();

        Assert.Empty(reopened.Items);
        Assert.True(reopened.ShowEmpty);
        Assert.Null(reopened.ErrorMessage);
        Assert.False(reopened.HasOfflineNotice);

        // Сеть всё-таки вызывалась: 404 не подменился сохранённым снимком.
        Assert.Collection(
            harness.Api.PageRequests,
            first => Assert.Null(first.Cursor),
            second => Assert.Null(second.Cursor));

        var snapshot = Assert.IsType<CacheEntry<BarberNotificationsSnapshot>>(
            await harness.Cache.ReadAsync<BarberNotificationsSnapshot>(
                CacheKeys.User(NotificationsResource)));

        Assert.Collection(
            snapshot.Value.Items,
            first => Assert.Equal(BarberCabinetData.NotificationId, first.Id),
            second => Assert.Equal(BarberCabinetData.SecondNotificationId, second.Id));
    }

    [Fact]
    public async Task ActivateAsync_UnauthorizedWithCache_DoesNotReplaceCacheAndShowsSessionError()
    {
        using var harness = new Harness();
        ArrangeFirstPage(harness);

        var online = harness.NewViewModel();

        await online.ActivateAsync();

        harness.Api.Page = _ => Task.FromException<PagedResponse<BarberNotificationResponse>>(
            BarberCabinetApiError.Create(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        var reopened = harness.NewViewModel();

        await reopened.ActivateAsync();

        Assert.Empty(reopened.Items);
        Assert.Equal(SessionExpiredText, reopened.ErrorMessage);
        Assert.True(reopened.ShowError);
        Assert.False(reopened.HasOfflineNotice);
        Assert.False(reopened.IsAutoRetrying);
        Assert.Collection(
            harness.Api.PageRequests,
            first => Assert.Null(first.Cursor),
            second => Assert.Null(second.Cursor));
    }

    [Fact]
    public async Task ActivateAsync_FreshResponseAfterOffline_ClearsNoticeAndShowsFreshRows()
    {
        using var harness = new Harness();
        ArrangeFirstPage(harness);

        var online = harness.NewViewModel();

        await online.ActivateAsync();

        harness.Connectivity.IsOnline = false;

        var viewModel = harness.NewViewModel();

        await viewModel.ActivateAsync();

        Assert.True(viewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Api.Page = _ => Task.FromResult(new PagedResponse<BarberNotificationResponse>(
            [BarberCabinetData.Notification(BarberCabinetData.SecondNotificationId, isRead: true)],
            null));
        harness.Api.UnreadCount = () => Task.FromResult(0);

        await viewModel.ActivateAsync();

        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);

        var item = Assert.Single(viewModel.Items);

        Assert.Equal(BarberCabinetData.SecondNotificationId, item.Id);
        Assert.Equal(0, viewModel.UnreadCount);
    }

    [Fact]
    public async Task ActivateAsync_ExpiredUserData_ShowsPreviousErrorAndNoNotice()
    {
        using var harness = new Harness();
        ArrangeFirstPage(harness);

        var online = harness.NewViewModel();

        await online.ActivateAsync();

        harness.Clock.UtcNow = BarberCabinetFixtures.Now.AddDays(31);
        harness.Connectivity.IsOnline = false;

        var viewModel = harness.NewViewModel();

        await viewModel.ActivateAsync();

        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.True(viewModel.ShowError);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Empty(viewModel.Items);

        // Просроченный кэш — промах: сеть по-прежнему не трогается, но и данных нет.
        Assert.Single(harness.Api.PageRequests);
        Assert.Equal(1, harness.Api.UnreadCalls);
    }

    [Fact]
    public async Task ActivateAsync_ExpiredUnreadCountCache_FallsBackToRows()
    {
        using var harness = new Harness();
        ArrangeFirstPage(harness);

        var online = harness.NewViewModel();

        await online.ActivateAsync();

        var snapshot = Assert.IsType<CacheEntry<BarberNotificationsSnapshot>>(
            await harness.Cache.ReadAsync<BarberNotificationsSnapshot>(
                CacheKeys.User(NotificationsResource)));

        // Снимок строк остаётся свежим, а счётчик непрочитанных уже старше месяца.
        var renewedAt = BarberCabinetFixtures.Now.AddDays(31);

        harness.Clock.UtcNow = renewedAt;
        await harness.Cache.WriteAsync(CacheKeys.User(NotificationsResource), snapshot.Value);
        harness.Connectivity.IsOnline = false;

        var viewModel = harness.NewViewModel();

        await viewModel.ActivateAsync();

        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(1, viewModel.UnreadCount);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(renewedAt), viewModel.OfflineNotice);
        Assert.Single(harness.Api.PageRequests);
    }

    [Fact]
    public async Task ActivateAsync_CachedRowsAndCount_UsesEarliestSavedAtForNotice()
    {
        using var harness = new Harness();
        ArrangeFirstPage(harness);

        var online = harness.NewViewModel();

        await online.ActivateAsync();

        var later = BarberCabinetFixtures.Now.AddHours(1);

        harness.Clock.UtcNow = later;
        await harness.Cache.WriteAsync(
            CacheKeys.User(CacheKeys.BarberNotificationsUnread),
            7);
        harness.Clock.UtcNow = later.AddHours(1);
        harness.Connectivity.IsOnline = false;

        var viewModel = harness.NewViewModel();

        await viewModel.ActivateAsync();

        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(BarberCabinetFixtures.Now), viewModel.OfflineNotice);
        Assert.Equal(7, viewModel.UnreadCount);
    }

    [Fact]
    public async Task ActivateAsync_OfflineSnapshotWithoutUnreadCount_FallsBackToRows()
    {
        using var harness = new Harness();
        ArrangeFirstPage(harness);

        var online = harness.NewViewModel();

        await online.ActivateAsync();

        await harness.Cache.RemoveAsync(
            CacheKeys.User(CacheKeys.BarberNotificationsUnread));
        harness.Connectivity.IsOnline = false;

        var viewModel = harness.NewViewModel();

        await viewModel.ActivateAsync();

        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(1, viewModel.UnreadCount);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(BarberCabinetFixtures.Now), viewModel.OfflineNotice);
        Assert.Single(harness.Api.PageRequests);
    }

    [Fact]
    public async Task LoadMore_Online_UpdatesSnapshotWithRowsAndCursor()
    {
        using var harness = new Harness();

        harness.Api.Page = cursor => cursor is null
            ? Task.FromResult(new PagedResponse<BarberNotificationResponse>(
                [BarberCabinetData.Notification()],
                "cursor-1"))
            : Task.FromResult(new PagedResponse<BarberNotificationResponse>(
                [BarberCabinetData.Notification(BarberCabinetData.SecondNotificationId)],
                "cursor-2"));
        harness.Api.UnreadCount = () => Task.FromResult(2);

        var viewModel = harness.NewViewModel();

        await viewModel.ActivateAsync();
        await viewModel.LoadMoreCommand.ExecuteAsync(null);

        var snapshot = Assert.IsType<CacheEntry<BarberNotificationsSnapshot>>(
            await harness.Cache.ReadAsync<BarberNotificationsSnapshot>(
                CacheKeys.User(NotificationsResource)));

        Assert.Equal("cursor-2", snapshot.Value.NextCursor);
        Assert.Collection(
            snapshot.Value.Items,
            first => Assert.Equal(BarberCabinetData.NotificationId, first.Id),
            second => Assert.Equal(BarberCabinetData.SecondNotificationId, second.Id));
        Assert.Collection(
            harness.Api.PageRequests,
            first => Assert.Null(first.Cursor),
            second => Assert.Equal("cursor-1", second.Cursor));
    }

    [Fact]
    public async Task LoadMore_OfflineWithSnapshot_ShowsExistingErrorAndKeepsRowsAndCursor()
    {
        using var harness = new Harness();

        harness.Api.Page = _ => Task.FromResult(new PagedResponse<BarberNotificationResponse>(
            [BarberCabinetData.Notification()],
            "cursor-1"));
        harness.Api.UnreadCount = () => Task.FromResult(1);

        var online = harness.NewViewModel();

        await online.ActivateAsync();

        harness.Connectivity.IsOnline = false;

        var viewModel = harness.NewViewModel();

        await viewModel.ActivateAsync();
        await viewModel.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(NetworkText, viewModel.LoadMoreError);
        Assert.True(viewModel.HasLoadMoreError);
        Assert.Single(viewModel.Items);
        Assert.True(viewModel.HasMore);
        Assert.True(viewModel.CanLoadMore);
        Assert.False(viewModel.IsLoadingMore);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Single(harness.Api.PageRequests);
    }

    [Fact]
    public async Task MarkAllRead_Offline_DoesNotChangeCacheOrShownRows()
    {
        using var harness = new Harness();

        harness.Api.Page = _ => Task.FromResult(new PagedResponse<BarberNotificationResponse>(
        [
            BarberCabinetData.Notification(),
            BarberCabinetData.Notification(BarberCabinetData.SecondNotificationId),
        ],
        null));
        harness.Api.UnreadCount = () => Task.FromResult(2);

        var online = harness.NewViewModel();

        await online.ActivateAsync();

        harness.Connectivity.IsOnline = false;

        var viewModel = harness.NewViewModel();

        await viewModel.ActivateAsync();

        harness.Api.MarkAllRead = () => Task.FromException(new HttpRequestException("offline"));

        await viewModel.MarkAllReadCommand.ExecuteAsync(null);

        Assert.Equal(1, harness.Api.MarkAllCalls);
        Assert.Equal(NetworkText, viewModel.MarkAllError);
        Assert.Null(viewModel.Announcement);
        Assert.Equal(2, viewModel.UnreadCount);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.All(viewModel.Items, item => Assert.True(item.IsUnread));

        var snapshot = Assert.IsType<CacheEntry<BarberNotificationsSnapshot>>(
            await harness.Cache.ReadAsync<BarberNotificationsSnapshot>(
                CacheKeys.User(NotificationsResource)));

        Assert.All(snapshot.Value.Items, item => Assert.Null(item.ReadAt));

        var count = Assert.IsType<CacheEntry<int>>(
            await harness.Cache.ReadAsync<int>(
                CacheKeys.User(CacheKeys.BarberNotificationsUnread)));

        Assert.Equal(2, count.Value);
    }

    [Fact]
    public async Task OpenAsync_OfflineMarkReadFailure_KeepsRowUnreadAndCacheUnchanged()
    {
        using var harness = new Harness();

        harness.Api.Page = _ => Task.FromResult(new PagedResponse<BarberNotificationResponse>(
            [BarberCabinetData.Notification()],
            null));
        harness.Api.UnreadCount = () => Task.FromResult(1);

        var online = harness.NewViewModel();

        await online.ActivateAsync();

        harness.Connectivity.IsOnline = false;

        var viewModel = harness.NewViewModel();

        await viewModel.ActivateAsync();

        harness.Api.MarkRead = _ => Task.FromException(new HttpRequestException("offline"));

        var opened = 0;

        viewModel.OpenRequested += (_, _) => opened++;

        await viewModel.OpenCommand.ExecuteAsync(viewModel.Items[0]);

        Assert.Equal(1, opened);
        Assert.True(Assert.Single(viewModel.Items).IsUnread);
        Assert.Equal(1, viewModel.UnreadCount);
        Assert.True(viewModel.HasOfflineNotice);
        Assert.Contains(BarberCabinetData.NotificationId, harness.Api.ReadIds);

        var snapshot = Assert.IsType<CacheEntry<BarberNotificationsSnapshot>>(
            await harness.Cache.ReadAsync<BarberNotificationsSnapshot>(
                CacheKeys.User(NotificationsResource)));

        Assert.All(snapshot.Value.Items, item => Assert.Null(item.ReadAt));
    }

    [Fact]
    public async Task ActivateAsync_WithoutOfflineReader_UsesApiEvenWhenOfflineAndLeavesCacheEmpty()
    {
        using var harness = new Harness(online: false, offlineReader: false);

        harness.Api.Page = _ => Task.FromResult(new PagedResponse<BarberNotificationResponse>(
            [BarberCabinetData.Notification()],
            null));
        harness.Api.UnreadCount = () => Task.FromResult(5);

        var viewModel = harness.NewViewModel();

        await viewModel.ActivateAsync();

        var item = Assert.Single(viewModel.Items);

        Assert.Equal(BarberCabinetData.NotificationId, item.Id);
        Assert.Equal(5, viewModel.UnreadCount);
        Assert.False(viewModel.HasOfflineNotice);
        Assert.Null(viewModel.OfflineNotice);
        Assert.Null(await harness.Cache.ReadAsync<BarberNotificationsSnapshot>(
            CacheKeys.User(NotificationsResource)));
        Assert.Null(await harness.Cache.ReadAsync<int>(
            CacheKeys.User(CacheKeys.BarberNotificationsUnread)));
    }

    /// <summary>
    /// Первая страница с непрочитанной и прочитанной строками и счётчиком из пяти.
    /// </summary>
    /// <param name="harness">Собранное окружение.</param>
    /// <param name="nextCursor">Курсор следующей страницы.</param>
    private static void ArrangeFirstPage(Harness harness, string? nextCursor = "cursor-2")
    {
        harness.Api.Page = _ => Task.FromResult(new PagedResponse<BarberNotificationResponse>(
        [
            BarberCabinetData.Notification(),
            BarberCabinetData.Notification(BarberCabinetData.SecondNotificationId, isRead: true),
        ],
        nextCursor));
        harness.Api.UnreadCount = () => Task.FromResult(5);
    }

    /// <summary>
    /// Собранное окружение: подменённый API, переключаемая сеть, часы и кэш в памяти.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        private readonly TaskCompletionSource _firstPageGate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _nextPageGate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly bool _withOfflineReader;
        private readonly List<BarberNotificationsViewModel> _viewModels = [];

        public Harness(bool online = true, bool offlineReader = true)
        {
            _withOfflineReader = offlineReader;
            Connectivity = new SwitchableConnectivity(online);
            Clock = new MutableTimeProvider(BarberCabinetFixtures.Now);
            Cache = new InMemoryLocalCache(Clock);
            Offline = new OfflineReader(Cache, Connectivity, Clock);
            Api = new FakeBarberInboxApi();
        }

        public FakeBarberInboxApi Api { get; }

        public SwitchableConnectivity Connectivity { get; }

        public MutableTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public OfflineReader Offline { get; }

        public BarberNotificationsViewModel NewViewModel()
        {
            var viewModel = new BarberNotificationsViewModel(
                Api,
                Clock,
                BarberCabinetRetry.Gated(_firstPageGate.Task),
                BarberCabinetRetry.Gated(_nextPageGate.Task),
                _withOfflineReader ? Offline : null);

            viewModel.Initialize(BarberCabinetFixtures.BarberProfileId);
            _viewModels.Add(viewModel);

            return viewModel;
        }

        public void Dispose()
        {
            foreach (var viewModel in _viewModels)
            {
                viewModel.Deactivate();
            }
        }
    }

    /// <summary>
    /// Сеть, которую тест переключает по ходу сценария.
    /// </summary>
    private sealed class SwitchableConnectivity(bool isOnline) : IConnectivity
    {
        public bool IsOnline { get; set; } = isOnline;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }

    /// <summary>
    /// Часы, которые тест двигает вперёд, чтобы проверить срок жизни кэша.
    /// </summary>
    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
