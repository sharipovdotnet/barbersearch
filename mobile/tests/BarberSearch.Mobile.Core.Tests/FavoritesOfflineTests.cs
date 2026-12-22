using System.Net;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки офлайн-чтения «Избранного»: сохранённый список, пометка и прежний путь без ридера.
/// </summary>
/// <remarks>
/// Экран делает одно чтение, поэтому проверяется именно оно: офлайн с кэшем и без него,
/// срок жизни записи, терминальные отказы, снятие пометки свежим ответом и поведение при
/// отключённом ридере. Кэш в памяти и фиксированные часы: тест не ждёт ни сети, ни месяца.
/// </remarks>
public sealed class FavoritesOfflineTests
{
    private static readonly Guid BarberProfileId = Guid.Parse("9e100000-0000-4000-8000-0000000000a1");
    private static readonly Guid SecondBarberProfileId = Guid.Parse("9e100000-0000-4000-8000-0000000000a2");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AddedAt = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    [Fact]
    public async Task InitializeAsync_OfflineWithCache_ShowsCachedListAndNotice()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Response(Favorite()));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowList);
        Assert.False(harness.ViewModel.ShowError);
        var item = Assert.Single(harness.ViewModel.Items);
        Assert.Equal(BarberProfileId, item.BarberProfileId);
        Assert.Equal("Тимур Мастеров", item.DisplayName);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.Equal(0, harness.Favorites.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCache_ShowsNetworkErrorWithoutRequest()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.Session.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.ShowList);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal(0, harness.Favorites.Calls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithExpiredCache_ShowsNetworkError()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Response(Favorite()));
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal(0, harness.Favorites.Calls);
    }

    [Fact]
    public async Task InitializeAsync_TransportFailureWithCache_ShowsCachedListAndNotice()
    {
        var harness = new Harness();
        await harness.WriteCacheAsync(Response(Favorite()));
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowList);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Single(harness.ViewModel.Items);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.Favorites.Calls);
    }

    [Fact]
    public async Task AppearAsync_FreshSuccess_ReplacesCacheAndClearsNotice()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.Connectivity.IsOnline = true;
        harness.Clock.Now = Now + TimeSpan.FromMinutes(5);
        harness.Favorites.List = () => Task.FromResult(Response(
            Favorite(),
            Favorite(SecondBarberProfileId, "Александр Второй")));

        await harness.ViewModel.AppearAsync();

        Assert.Equal(2, harness.ViewModel.Items.Count);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.Favorites.Calls);

        var entry = await harness.Cache.ReadAsync<MyFavoritesResponse>(
            CacheKeys.User(CacheKeys.Favorites));
        Assert.NotNull(entry);
        Assert.Equal(2, entry!.Value.Items.Count);
        Assert.Equal(harness.Clock.Now, entry.SavedAt);
    }

    [Fact]
    public async Task AppearAsync_OfflineWithCache_KeepsRowsAndNoticeWithoutRequest()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();

        harness.Favorites.List = () => Task.FromResult(Response(
            Favorite(),
            Favorite(SecondBarberProfileId, "Александр Второй")));

        await harness.ViewModel.AppearAsync();

        Assert.Single(harness.ViewModel.Items);
        Assert.False(harness.ViewModel.ShowError);
        Assert.True(harness.ViewModel.HasOfflineNotice);
        Assert.Equal(OfflineText.Notice(Now), harness.ViewModel.OfflineNotice);
        Assert.Equal(0, harness.Favorites.Calls);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_DoesNotUseCache()
    {
        var harness = new Harness();
        await harness.WriteCacheAsync(Response(Favorite()));
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.Session.IsAuthenticated);
        Assert.False(harness.ViewModel.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowSignedOut);
        Assert.False(harness.ViewModel.ShowList);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal(1, harness.Favorites.Calls);
    }

    [Fact]
    public async Task InitializeAsync_NotFound_DoesNotUseCache()
    {
        var harness = new Harness();
        await harness.WriteCacheAsync(Response(Favorite()));
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            ApiError(HttpStatusCode.NotFound, "user.notFound"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.Session.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowError);
        Assert.NotNull(harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal(1, harness.Favorites.Calls);
    }

    [Fact]
    public async Task ApplySignedOutState_AfterCachedList_ClearsNotice()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Response(Favorite()));
        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.HasOfflineNotice);

        harness.ViewModel.ApplySignedOutState();

        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
        Assert.True(harness.ViewModel.ShowSignedOut);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_ReadsApiDirectlyAndShowsNoNotice()
    {
        var harness = new Harness(withOffline: false);
        harness.Connectivity.IsOnline = false;
        await harness.WriteCacheAsync(Response(Favorite()));
        harness.Favorites.List = () => Task.FromResult(Response(Favorite()));

        await harness.ViewModel.InitializeAsync();

        Assert.Single(harness.ViewModel.Items);
        Assert.True(harness.ViewModel.ShowList);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Null(harness.ViewModel.OfflineNotice);
        Assert.Equal(1, harness.Favorites.Calls);
    }

    [Fact]
    public async Task InitializeAsync_WithoutOfflineReader_TransportFailureShowsError()
    {
        var harness = new Harness(withOffline: false);
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.HasOfflineNotice);
        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal(1, harness.Favorites.Calls);
    }

    /// <summary>
    /// Строка избранного с разумными значениями по умолчанию.
    /// </summary>
    private static FavoriteBarberResponse Favorite(
        Guid? barberProfileId = null,
        string displayName = "Тимур Мастеров") =>
        new(
            barberProfileId ?? BarberProfileId,
            displayName,
            null,
            Grade.SeniorBarber,
            4.8m,
            12,
            IsVerified: true,
            IsActive: true,
            "E2E Studio",
            "Москва",
            PlaceKind.Salon,
            AddedAt);

    private static MyFavoritesResponse Response(params FavoriteBarberResponse[] items) =>
        new([.. items]);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Цикл с мгновенными паузами: тест не ждёт настоящих секунд.
    /// </summary>
    private static AutoRetryLoop FastRetry() =>
        new(
            static (_, _) => Task.CompletedTask,
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Собранный экран: сессия, кэш в памяти, ридер и ViewModel.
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

            ViewModel = new FavoritesViewModel(
                Favorites,
                Session,
                FastRetry(),
                withOffline ? Offline : null);
        }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FakeFavoritesApi Favorites { get; } = new();

        public FakeConnectivity Connectivity { get; } = new() { IsOnline = true };

        public FixedTimeProvider Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public OfflineReader Offline { get; }

        public FavoritesViewModel ViewModel { get; }

        public Task WriteCacheAsync(MyFavoritesResponse response) =>
            Cache.WriteAsync(CacheKeys.User(CacheKeys.Favorites), response, CancellationToken.None);
    }

    /// <summary>
    /// Подменённый клиент избранного: список задаётся тестом.
    /// </summary>
    private sealed class FakeFavoritesApi : IFavoritesApi
    {
        public Func<Task<MyFavoritesResponse>> List { get; set; } =
            () => Task.FromResult(new MyFavoritesResponse([]));

        public int Calls { get; private set; }

        public Task<MyFavoritesResponse> GetFavoritesAsync(
            CancellationToken cancellationToken = default)
        {
            Calls++;

            return List();
        }

        public Task AddFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Список избранного не добавляет мастеров.");

        public Task RemoveFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Список избранного не убирает мастеров.");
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
