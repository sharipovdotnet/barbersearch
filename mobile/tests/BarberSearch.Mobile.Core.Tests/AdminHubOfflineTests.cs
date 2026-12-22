using System.Net;
using BarberSearch.Contracts.Admin;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels.Admin;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-чтения хаба администрирования: сохранённая сводка, пометка и прежний путь
/// без ридера.
/// </summary>
/// <remarks>
/// Экран делает одно чтение, поэтому проверяется именно оно: офлайн с кэшем и без него, срок
/// жизни записи, терминальные отказы, снятие пометки свежим ответом, отказ в доступе после
/// показанного кэша и поведение при отключённом ридере. Кэш в памяти и фиксированные часы:
/// тест не ждёт ни сети, ни месяца.
/// </remarks>
public sealed class AdminHubOfflineTests
{
    /// <summary>
    /// Опорный момент: 1 декабря 2026, 10:00 UTC.
    /// </summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    [Fact]
    public async Task InitializeAsync_OfflineWithCache_ShowsCachedSummaryAndNotice()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Summary(
            reviews: 12,
            pendingAvatars: 2,
            pendingPortfolio: 5,
            unverifiedBarbers: 1,
            pendingRequests: 4,
            awaitingSupport: 3));
        harness.Clock.Now = Now + TimeSpan.FromHours(2);

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.IsFirstLoading);
        Assert.False(harness.ViewModel.IsRefreshing);

        // Бейджи и подписи строятся по сохранённой сводке, а не по пустым строкам.
        Assert.Equal(12, harness.ViewModel.Sections[0].PendingCount);
        Assert.Equal("12", harness.ViewModel.Sections[0].BadgeText);
        Assert.Equal(7, harness.ViewModel.Sections[1].PendingCount);
        Assert.Equal("7", harness.ViewModel.Sections[1].BadgeText);
        Assert.Equal(1, harness.ViewModel.Sections[2].PendingCount);
        Assert.Equal(4, harness.ViewModel.Sections[3].PendingCount);
        Assert.Equal(3, harness.ViewModel.Sections[4].PendingCount);

        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);

        // «Обновлено в» у сохранённого снимка — время его сохранения, а не чтения.
        Assert.Equal(AdminText.UpdatedAt(Now), harness.ViewModel.UpdatedAtText);
        Assert.Equal(0, harness.SummaryApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCache_ShowsNetworkErrorAndDoesNotCallApi()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;

        await harness.ViewModel.InitializeAsync();

        // Прежнее поведение без кэша: та же сетевая ошибка и тот же путь повтора.
        Assert.True(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(0, harness.SummaryApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithExpiredCache_ShowsNetworkError()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Summary(reviews: 12));
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(0, harness.SummaryApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_TransportFailureWithCache_ShowsCachedSummaryAndNotice()
    {
        var harness = new Harness();
        await harness.WriteCacheAsync(Summary(reviews: 5, pendingRequests: 2));
        harness.SummaryApi.Get = _ => Task.FromException<AdminSummaryResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal(5, harness.ViewModel.Sections[0].PendingCount);
        Assert.Equal(2, harness.ViewModel.Sections[3].PendingCount);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.SummaryApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_FreshSuccessAfterCachedRead_ReplacesCacheAndClearsNotice()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Summary(reviews: 12));
        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Clock.Now = Now + TimeSpan.FromMinutes(5);
        harness.SummaryApi.Get = _ => Task.FromResult(Summary(reviews: 9));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(9, harness.ViewModel.Sections[0].PendingCount);
        Assert.Equal("9", harness.ViewModel.Sections[0].BadgeText);
        Assert.Equal(1, harness.SummaryApi.Calls);

        var entry = await harness.Cache.ReadAsync<AdminSummaryResponse>(
            CacheKeys.User(CacheKeys.AdminSummary));

        Assert.NotNull(entry);
        Assert.Equal(9, entry!.Value.Reviews.PendingCount);
        Assert.Equal(harness.Clock.Now, entry.SavedAt);
    }

    [Fact]
    public async Task RefreshAsync_OfflineWithCache_KeepsCachedSummaryWithoutCallingApi()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Summary(reviews: 12));
        await harness.ViewModel.InitializeAsync();

        // Свайп вниз в офлайне — тот же путь чтения: снимок остаётся, сеть не трогается.
        harness.SummaryApi.Get = _ => Task.FromResult(Summary(reviews: 1));

        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.IsRefreshing);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Equal(12, harness.ViewModel.Sections[0].PendingCount);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(0, harness.SummaryApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_DoesNotUseCache()
    {
        var harness = new Harness();
        await harness.Session.EnsureLoadedAsync();
        await harness.WriteCacheAsync(Summary(reviews: 12));
        harness.SummaryApi.Get = _ => Task.FromException<AdminSummaryResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.InitializeAsync();

        // Сохранённая сводка не заменяет конец сессии: пара стёрта, экран просит войти.
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);
        Assert.True(harness.ViewModel.IsSignInRequired);
        Assert.True(harness.ViewModel.ShowSignInRequired);
        Assert.False(harness.ViewModel.ShowForbidden);
        Assert.False(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.SummaryApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_NotFound_DoesNotUseCache()
    {
        var harness = new Harness();
        await harness.WriteCacheAsync(Summary(reviews: 12));
        harness.SummaryApi.Get = _ => Task.FromException<AdminSummaryResponse>(
            ApiError(HttpStatusCode.NotFound, "admin.summary.notFound"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.NotNull(harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.SummaryApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_ForbiddenAfterCachedRead_ShowsForbiddenAndClearsNotice()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Summary(reviews: 12));
        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.SummaryApi.Get = _ => Task.FromException<AdminSummaryResponse>(
            ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await harness.ViewModel.InitializeAsync();

        // Отказ не подменяется кэшем, а пометка снимается: сохранённый список скрыт.
        Assert.True(harness.ViewModel.IsForbidden);
        Assert.True(harness.ViewModel.ShowForbidden);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.SummaryApi.Calls);
    }

    [Fact]
    public async Task ApplySignedOutState_AfterCachedRead_ClearsOfflineNotice()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Summary(reviews: 12));
        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.ViewModel.ApplySignedOutState();

        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.True(harness.ViewModel.ShowSignInRequired);
        Assert.False(harness.ViewModel.ShowContent);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_ReadsApiDirectlyAndShowsNoNotice()
    {
        var harness = new Harness(withOffline: false);
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Summary(reviews: 12));
        harness.SummaryApi.Get = _ => Task.FromResult(Summary(reviews: 4));

        await harness.ViewModel.InitializeAsync();

        // Без ридера подсказка о сети экрану неизвестна: прежний прямой запрос и никакой пометки.
        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(4, harness.ViewModel.Sections[0].PendingCount);
        Assert.Equal(1, harness.SummaryApi.Calls);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_TransportFailureShowsError()
    {
        var harness = new Harness(withOffline: false);
        harness.SummaryApi.Get = _ => Task.FromException<AdminSummaryResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(1, harness.SummaryApi.Calls);
    }

    /// <summary>
    /// Снимок сводки; по умолчанию все очереди пусты.
    /// </summary>
    /// <param name="reviews">Сколько отзывов на модерации.</param>
    /// <param name="pendingAvatars">Сколько аватаров ждёт проверки.</param>
    /// <param name="pendingPortfolio">Сколько работ портфолио ждёт проверки.</param>
    /// <param name="unverifiedBarbers">Сколько профилей без подтверждения.</param>
    /// <param name="pendingRequests">Сколько заявок в очереди.</param>
    /// <param name="awaitingSupport">Сколько обращений поддержки ждёт ответа.</param>
    /// <returns>Ответ сервера с заданными очередями.</returns>
    private static AdminSummaryResponse Summary(
        int reviews = 0,
        int pendingAvatars = 0,
        int pendingPortfolio = 0,
        int unverifiedBarbers = 0,
        int pendingRequests = 0,
        int awaitingSupport = 0) =>
        new(
            new AdminSummaryReviewsResponse(reviews, null),
            new AdminSummaryBarbersResponse(unverifiedBarbers),
            new AdminSummarySalonsResponse(0, 0),
            new AdminSummaryPhotosResponse(pendingAvatars, pendingPortfolio),
            new AdminSummaryUsersResponse(0),
            new AdminSummaryBarberRequestsResponse(pendingRequests),
            new AdminSummaryBookingsResponse(0),
            new AdminSummarySupportResponse(awaitingSupport));

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Цикл с мгновенными паузами: тест не ждёт настоящих секунд.
    /// </summary>
    /// <returns>Цикл повтора без настоящих пауз.</returns>
    private static AutoRetryLoop FastRetry() =>
        new(
            static (_, _) => Task.CompletedTask,
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Собранный экран: сессия, кэш в памяти, ридер и ViewModel хаба.
    /// </summary>
    private sealed class Harness
    {
        public Harness(bool withTokens = true, bool withOffline = true)
        {
            Store = new FakeTokenStore
            {
                Tokens = withTokens ? new StoredTokens("access-1", "refresh-1") : null,
            };
            Session = new TokenSession(Store);
            Clock = new FixedTimeProvider(Now);
            Cache = new InMemoryLocalCache(Clock);
            Offline = new OfflineReader(Cache, Connectivity, Clock);

            ViewModel = new AdminHubViewModel(
                SummaryApi,
                Session,
                Clock,
                FastRetry(),
                withOffline ? Offline : null);
        }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FakeSummaryApi SummaryApi { get; } = new();

        public FakeConnectivity Connectivity { get; } = new() { IsOnline = true };

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public OfflineReader Offline { get; }

        public AdminHubViewModel ViewModel { get; }

        public Task WriteCacheAsync(AdminSummaryResponse summary) =>
            Cache.WriteAsync(
                CacheKeys.User(CacheKeys.AdminSummary),
                summary,
                CancellationToken.None);
    }

    /// <summary>
    /// Подменённый клиент сводки: ответ задаётся делегатом, вызовы считаются.
    /// </summary>
    private sealed class FakeSummaryApi : IAdminSummaryApi
    {
        public int Calls { get; private set; }

        public Func<CancellationToken, Task<AdminSummaryResponse>> Get { get; set; } =
            _ => Task.FromResult(Summary());

        public Task<AdminSummaryResponse> GetSummaryAsync(
            CancellationToken cancellationToken = default)
        {
            Calls++;

            return Get(cancellationToken);
        }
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
    /// Подсказка о сети, которой управляет тест.
    /// </summary>
    private sealed class FakeConnectivity : IConnectivity
    {
        private bool _isOnline;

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
    /// Часы, которые тест переводит вручную: срок жизни проверяется без ожидания.
    /// </summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
