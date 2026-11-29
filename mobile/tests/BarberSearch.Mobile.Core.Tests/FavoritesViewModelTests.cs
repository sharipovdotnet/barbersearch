using System.Net;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки экрана «Избранное»: загрузка, пустое состояние, сбой, вход и повтор.
/// </summary>
/// <remarks>
/// Список — одно чтение за визит страницы: сервер отдаёт избранное целиком, без пагинации.
/// Поэтому здесь нет курсоров и догрузки, зато проверяются состояния экрана и правило
/// «ошибка чтения повторяется сама, пока страница видна».
/// </remarks>
public sealed class FavoritesViewModelTests
{
    private static readonly Guid BarberProfileId = Guid.Parse("9e100000-0000-4000-8000-0000000000a1");
    private static readonly Guid SecondBarberProfileId = Guid.Parse("9e100000-0000-4000-8000-0000000000a2");
    private static readonly DateTimeOffset AddedAt = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    private const string LoadErrorText = "Не удалось загрузить избранное.";
    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";
    private const string TooManyRequestsText = "Слишком много запросов. Подождите минуту и повторите.";

    [Fact]
    public async Task InitializeAsync_Items_LoadsListInServerOrder()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse(
            [Favorite(), Favorite(SecondBarberProfileId, "Александр Второй", isActive: false)]));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowList);
        Assert.Equal(2, harness.ViewModel.Items.Count);

        var first = harness.ViewModel.Items[0];
        Assert.Equal(BarberProfileId, first.BarberProfileId);
        Assert.Equal("Тимур Мастеров", first.DisplayName);
        Assert.Equal("ТМ", first.Initials);
        Assert.Equal("Старший мастер", first.GradeText);
        Assert.Equal("4,8 · 12 отзывов", first.RatingText);
        Assert.Equal("E2E Studio · Москва · Барбершоп", first.PlaceText);
        Assert.True(first.IsVerified);
        Assert.True(first.IsActive);
        Assert.False(first.HasStatus);

        var second = harness.ViewModel.Items[1];
        Assert.Equal("Александр Второй", second.DisplayName);
        Assert.True(second.HasStatus);
        Assert.Equal("Не в каталоге", second.StatusText);
    }

    [Fact]
    public async Task InitializeAsync_Empty_ShowsEmptyState()
    {
        var harness = new Harness();

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowList);
        Assert.True(harness.ViewModel.ShowEmptyState);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Empty(harness.ViewModel.Items);
        Assert.Equal("Пока нет избранных мастеров.", harness.ViewModel.EmptyStateTitle);
    }

    [Fact]
    public async Task InitializeAsync_FirstLoad_OnlyOncePerVisit()
    {
        var harness = new Harness();

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.InitializeAsync();

        Assert.Equal(1, harness.Favorites.Calls);
    }

    [Fact]
    public async Task InitializeAsync_NetworkFailure_ShowsErrorAndKeepsSession()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.Session.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowError);
        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.ShowList);
    }

    [Fact]
    public async Task InitializeAsync_TooManyRequests_ShowsRateLimitText()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            ApiError(HttpStatusCode.TooManyRequests, "auth.rateLimit"));

        await harness.ViewModel.InitializeAsync();

        Assert.Equal(TooManyRequestsText, harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_ClearsSessionAndShowsSignedOut()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.Session.IsAuthenticated);
        Assert.False(harness.ViewModel.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowSignedOut);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Empty(harness.ViewModel.Items);
    }

    [Fact]
    public async Task InitializeAsync_NoSession_ShowsSignedOutWithoutRequest()
    {
        var harness = new Harness(withTokens: false);

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowSignedOut);
        Assert.Equal(0, harness.Favorites.Calls);
    }

    [Fact]
    public async Task RetryAsync_AfterError_LoadsList()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);

        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse([Favorite()]));
        await harness.ViewModel.RetryCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.ShowError);
        Assert.True(harness.ViewModel.ShowList);
        Assert.Single(harness.ViewModel.Items);
    }

    [Fact]
    public async Task AppearAsync_ReturnAfterFirstLoad_RefreshesListSilently()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse([Favorite()]));

        await harness.ViewModel.AppearAsync();

        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse(
            [Favorite(), Favorite(SecondBarberProfileId, "Александр Второй")]));
        await harness.ViewModel.AppearAsync();

        Assert.Equal(2, harness.ViewModel.Items.Count);
        Assert.Equal(2, harness.Favorites.Calls);
        Assert.False(harness.ViewModel.IsFirstLoading);
        Assert.False(harness.ViewModel.IsRefreshing);
    }

    [Fact]
    public async Task RefreshAsync_ReplacesItems()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse([Favorite()]));
        await harness.ViewModel.InitializeAsync();

        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse(
            [Favorite(), Favorite(SecondBarberProfileId, "Александр Второй")]));
        await harness.ViewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.ViewModel.Items.Count);
        Assert.False(harness.ViewModel.IsRefreshing);
    }

    [Fact]
    public async Task ApplySignedOutState_ClearsItemsAndShowsSignedOut()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse([Favorite()]));
        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.ApplySignedOutState();

        Assert.False(harness.ViewModel.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowSignedOut);
        Assert.Empty(harness.ViewModel.Items);
        Assert.Null(harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task StartAutoRetry_TransportFailure_RetriesUntilSuccess()
    {
        var harness = new Harness(autoRetry: FastRetry());
        var calls = 0;

        harness.Favorites.List = () =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                return Task.FromException<MyFavoritesResponse>(new HttpRequestException("refused"));
            }

            return Task.FromResult(new MyFavoritesResponse([Favorite()]));
        };

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);

        harness.ViewModel.StartAutoRetry();
        await harness.ViewModel.AutoRetryCompletion;

        Assert.Equal(1, harness.ViewModel.AutoRetry.Attempts);
        Assert.False(harness.ViewModel.IsAutoRetrying);
        Assert.False(harness.ViewModel.ShowError);
        Assert.Single(harness.ViewModel.Items);
    }

    [Fact]
    public async Task StartAutoRetry_TerminalFailure_DoesNotStart()
    {
        var harness = new Harness(autoRetry: FastRetry());
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.StartAutoRetry();

        Assert.Equal(0, harness.ViewModel.AutoRetry.Attempts);
        Assert.False(harness.ViewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task InitializeAsync_ItemWithoutRating_ShowsNoReviewsText()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse(
            [Favorite(barberProfileId: BarberProfileId, rating: null, reviewsCount: 0)]));

        await harness.ViewModel.InitializeAsync();

        Assert.Equal("Пока нет отзывов", Assert.Single(harness.ViewModel.Items).RatingText);
    }

    [Fact]
    public async Task InitializeAsync_UnverifiedProfile_ShowsPendingStatus()
    {
        var harness = new Harness();
        harness.Favorites.List = () => Task.FromResult(new MyFavoritesResponse(
            [Favorite(isVerified: false)]));

        await harness.ViewModel.InitializeAsync();

        Assert.Equal("На проверке", Assert.Single(harness.ViewModel.Items).StatusText);
    }

    /// <summary>
    /// Строка избранного с разумными значениями по умолчанию.
    /// </summary>
    private static FavoriteBarberResponse Favorite(
        Guid? barberProfileId = null,
        string displayName = "Тимур Мастеров",
        decimal? rating = 4.8m,
        int reviewsCount = 12,
        bool isVerified = true,
        bool isActive = true) =>
        new(
            barberProfileId ?? BarberProfileId,
            displayName,
            null,
            Grade.SeniorBarber,
            rating,
            reviewsCount,
            isVerified,
            isActive,
            "E2E Studio",
            "Москва",
            PlaceKind.Salon,
            AddedAt);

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
    /// Собранный экран: сессия с парой, подменённый клиент избранного и ViewModel.
    /// </summary>
    private sealed class Harness
    {
        public Harness(bool withTokens = true, AutoRetryLoop? autoRetry = null)
        {
            Store = new FakeTokenStore
            {
                Tokens = withTokens ? new StoredTokens("access-1", "refresh-1") : null,
            };
            Session = new TokenSession(Store);

            ViewModel = new FavoritesViewModel(Favorites, Session, autoRetry);
        }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FakeFavoritesApi Favorites { get; } = new();

        public FavoritesViewModel ViewModel { get; }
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
}
