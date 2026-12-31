using System.Net;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Офлайн-чтение переключателя «в избранном»: состояние из кэша, пометка и неизменность
/// записи без сети.
/// </summary>
/// <remarks>
/// Список избранного — показываемые данные, поэтому сохранённый список отдаёт момент
/// сохранения, а вспомогательное <c>/me</c> — нет. Добавление и удаление в кэш не пишутся:
/// без сети они дают прежнюю сетевую ошибку и не трогают ни признак, ни сохранённый список.
/// </remarks>
public sealed class BarberFavoriteToggleOfflineTests
{
    private static readonly Guid UserId = Guid.Parse("9e500000-0000-4000-8000-000000000001");
    private static readonly Guid BarberProfileId = Guid.Parse("9e500000-0000-4000-8000-000000000002");

    private static readonly DateTimeOffset Now = new(2026, 11, 14, 22, 0, 0, TimeSpan.Zero);

    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    [Fact]
    public async Task InitializeAsync_OfflineCachedFavorites_SelectsHeartAndUsesFavoritesSavedAt()
    {
        using var harness = new Harness(online: false);
        harness.GoOffline();

        var meAt = Now.AddHours(-2);
        var favoritesAt = Now.AddHours(-1);

        await WriteAtAsync(harness, meAt, CacheKeys.User(CacheKeys.AuthMe), MeResponse());
        await WriteAtAsync(
            harness,
            favoritesAt,
            CacheKeys.User(CacheKeys.Favorites),
            new MyFavoritesResponse([FavoriteOf()]));

        harness.Time.Now = Now;

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.True(harness.Toggle.IsAvailable);
        Assert.True(harness.Toggle.IsAuthenticated);
        Assert.True(harness.Toggle.IsFavorite);

        // /me старше списка, но вспомогательное чтение пометку не включает: дата — от списка.
        Assert.Equal(favoritesAt, harness.Toggle.OfflineSavedAt);
        Assert.Equal(0, harness.Account.Calls);
        Assert.Equal(0, harness.Favorites.ListCalls);
    }

    [Fact]
    public async Task InitializeAsync_FreshFavorites_ClearsOfflineSavedAt()
    {
        using var harness = new Harness(online: false);
        harness.GoOffline();

        await WriteAtAsync(
            harness,
            Now.AddHours(-1),
            CacheKeys.User(CacheKeys.AuthMe),
            MeResponse());
        await WriteAtAsync(
            harness,
            Now.AddHours(-1),
            CacheKeys.User(CacheKeys.Favorites),
            new MyFavoritesResponse([FavoriteOf()]));

        harness.Time.Now = Now;

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.True(harness.Toggle.IsFavorite);
        Assert.NotNull(harness.Toggle.OfflineSavedAt);

        harness.GoOnline();

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.True(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.Null(harness.Toggle.OfflineSavedAt);
        Assert.Equal(1, harness.Account.Calls);
        Assert.Equal(1, harness.Favorites.ListCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineExpiredFavoritesCache_TreatsAsMiss()
    {
        using var harness = new Harness(online: false);
        harness.GoOffline();

        await WriteAtAsync(
            harness,
            Now.AddDays(-31),
            CacheKeys.User(CacheKeys.Favorites),
            new MyFavoritesResponse([FavoriteOf()]));
        await WriteAtAsync(harness, Now, CacheKeys.User(CacheKeys.AuthMe), MeResponse());

        harness.Time.Now = Now;

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.True(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.Null(harness.Toggle.OfflineSavedAt);
        Assert.Equal(0, harness.Favorites.ListCalls);
        Assert.Equal(0, harness.Account.Calls);
    }

    [Fact]
    public async Task InitializeAsync_CachedFavoritesWithUnauthorized_DoesNotUseCacheAndClearsSession()
    {
        using var harness = new Harness();
        var favoritesAt = Now.AddHours(-1);

        await WriteAtAsync(
            harness,
            favoritesAt,
            CacheKeys.User(CacheKeys.Favorites),
            new MyFavoritesResponse([FavoriteOf()]));

        harness.Time.Now = Now;
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.False(harness.Session.IsAuthenticated);
        Assert.False(harness.Toggle.IsAuthenticated);
        Assert.False(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.Null(harness.Toggle.OfflineSavedAt);
        Assert.Equal(1, harness.Favorites.ListCalls);
    }

    [Fact]
    public async Task InitializeAsync_CachedFavoritesWithNotFound_DoesNotUseCache()
    {
        using var harness = new Harness();
        var favoritesAt = Now.AddHours(-1);

        await WriteAtAsync(
            harness,
            favoritesAt,
            CacheKeys.User(CacheKeys.Favorites),
            new MyFavoritesResponse([FavoriteOf()]));

        harness.Time.Now = Now;
        harness.Favorites.List = () => Task.FromException<MyFavoritesResponse>(
            ApiError(HttpStatusCode.NotFound));

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.True(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.Null(harness.Toggle.OfflineSavedAt);
        Assert.Equal(1, harness.Favorites.ListCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineWithoutCache_HidesToggleWithoutNetwork()
    {
        using var harness = new Harness(online: false);
        harness.GoOffline();

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.False(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsBusy);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.Null(harness.Toggle.OfflineSavedAt);
        Assert.Equal(0, harness.Account.Calls);
        Assert.Equal(0, harness.Favorites.ListCalls);
    }

    [Fact]
    public async Task InitializeAsync_OfflineNull_KeepsOnlineBehaviorWithoutCache()
    {
        using var harness = new Harness(withReader: false);

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.True(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.Null(harness.Toggle.OfflineSavedAt);
        Assert.Equal(1, harness.Account.Calls);
        Assert.Equal(1, harness.Favorites.ListCalls);
        Assert.Null(await harness.Cache.ReadAsync<MeResponse>(CacheKeys.User(CacheKeys.AuthMe)));
        Assert.Null(await harness.Cache.ReadAsync<MyFavoritesResponse>(
            CacheKeys.User(CacheKeys.Favorites)));
    }

    [Fact]
    public async Task ToggleCommand_OfflineAdd_KeepsStateCacheAndSavedAt()
    {
        using var harness = new Harness(online: false);
        harness.GoOffline();

        var savedAt = Now.AddHours(-1);

        await WriteAtAsync(harness, savedAt, CacheKeys.User(CacheKeys.AuthMe), MeResponse());
        await WriteAtAsync(
            harness,
            savedAt,
            CacheKeys.User(CacheKeys.Favorites),
            new MyFavoritesResponse([]));

        harness.Time.Now = Now;

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.True(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsFavorite);
        Assert.Equal(savedAt, harness.Toggle.OfflineSavedAt);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        Assert.False(harness.Toggle.IsFavorite);
        Assert.True(harness.Toggle.HasError);
        Assert.Equal(NetworkText, harness.Toggle.ErrorText);
        Assert.Equal(savedAt, harness.Toggle.OfflineSavedAt);
        Assert.Empty(harness.Favorites.RemoveCalls);

        var add = Assert.Single(harness.Favorites.AddCalls);

        Assert.Equal(UserId, add.UserId);
        Assert.Equal(BarberProfileId, add.BarberProfileId);

        var entry = await harness.Cache.ReadAsync<MyFavoritesResponse>(
            CacheKeys.User(CacheKeys.Favorites));

        Assert.NotNull(entry);
        Assert.Empty(entry!.Value.Items);
        Assert.Equal(savedAt, entry.SavedAt);
    }

    [Fact]
    public async Task ToggleCommand_OfflineRemove_KeepsStateCacheAndSavedAt()
    {
        using var harness = new Harness(online: false);
        harness.GoOffline();

        var savedAt = Now.AddHours(-1);

        await WriteAtAsync(harness, savedAt, CacheKeys.User(CacheKeys.AuthMe), MeResponse());
        await WriteAtAsync(
            harness,
            savedAt,
            CacheKeys.User(CacheKeys.Favorites),
            new MyFavoritesResponse([FavoriteOf()]));

        harness.Time.Now = Now;

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.True(harness.Toggle.IsAvailable);
        Assert.True(harness.Toggle.IsFavorite);

        await harness.Toggle.ToggleCommand.ExecuteAsync(null);

        Assert.True(harness.Toggle.IsFavorite);
        Assert.True(harness.Toggle.HasError);
        Assert.Equal(NetworkText, harness.Toggle.ErrorText);
        Assert.Equal(savedAt, harness.Toggle.OfflineSavedAt);
        Assert.Empty(harness.Favorites.AddCalls);

        var remove = Assert.Single(harness.Favorites.RemoveCalls);

        Assert.Equal(UserId, remove.UserId);
        Assert.Equal(BarberProfileId, remove.BarberProfileId);

        var entry = await harness.Cache.ReadAsync<MyFavoritesResponse>(
            CacheKeys.User(CacheKeys.Favorites));

        Assert.NotNull(entry);
        Assert.Single(entry!.Value.Items);
        Assert.Equal(savedAt, entry.SavedAt);
    }

    [Fact]
    public async Task ApplySignedOutState_AfterCachedFavorites_ClearsOfflineSavedAt()
    {
        using var harness = new Harness(online: false);
        harness.GoOffline();

        await WriteAtAsync(
            harness,
            Now.AddHours(-1),
            CacheKeys.User(CacheKeys.AuthMe),
            MeResponse());
        await WriteAtAsync(
            harness,
            Now.AddHours(-1),
            CacheKeys.User(CacheKeys.Favorites),
            new MyFavoritesResponse([FavoriteOf()]));

        harness.Time.Now = Now;

        await harness.Toggle.InitializeAsync(BarberProfileId);

        Assert.NotNull(harness.Toggle.OfflineSavedAt);

        harness.Toggle.ApplySignedOutState();

        Assert.Null(harness.Toggle.OfflineSavedAt);
        Assert.False(harness.Toggle.IsAvailable);
        Assert.False(harness.Toggle.IsAuthenticated);
        Assert.False(harness.Toggle.IsFavorite);
    }

    /// <summary>
    /// Кладёт значение в кэш в заданный момент: от него считается пометка.
    /// </summary>
    private static async Task WriteAtAsync<T>(
        Harness harness,
        DateTimeOffset at,
        string key,
        T value)
    {
        harness.Time.Now = at;

        await harness.Cache.WriteAsync(key, value);
    }

    private static MeResponse MeResponse() =>
        new(UserId, "client@example.com", "Customer", null, true);

    private static FavoriteBarberResponse FavoriteOf() =>
        new(
            BarberProfileId,
            "Тимур Мастеров",
            null,
            Grade.SeniorBarber,
            4.8m,
            1,
            true,
            true,
            "E2E Studio",
            "Москва",
            PlaceKind.Salon,
            Now);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, params string[] codes) =>
        new(statusCode, "Request failed.", codes, new Dictionary<string, string[]>());

    /// <summary>
    /// Часы для расчёта срока жизни кэша: тест переставляет «сейчас» сам.
    /// </summary>
    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// Подсказка о сети: офлайн-тест переключает её вручную.
    /// </summary>
    private sealed class FakeConnectivity : IConnectivity
    {
        public bool IsOnline { get; set; }

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }

    /// <summary>
    /// Подменённый аккаунт: <c>/me</c> отдаёт клиента без профиля мастера.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public Func<Task<MeResponse>> Me { get; set; } = () => Task.FromResult(MeResponse());

        public int Calls { get; private set; }

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default)
        {
            Calls++;

            return Me();
        }

        public Task<MyProfileResponse> GetMyProfileAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Переключатель не читает профиль аккаунта.");

        public Task UpdateProfileAsync(
            Guid userId,
            string firstName,
            string lastName,
            string? phoneNumber,
            string? avatarUrl,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null,
            string? telegramUsername = null,
             string? maxUsername = null) =>
            throw new NotSupportedException("Переключатель не правит профиль аккаунта.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Переключатель не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Переключатель не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Переключатель не подтверждает email.");
    }

    /// <summary>
    /// Подменённое избранное: список, добавление и удаление задаются тестом.
    /// </summary>
    private sealed class FakeFavoritesApi : IFavoritesApi
    {
        public Func<Task<MyFavoritesResponse>> List { get; set; } =
            () => Task.FromResult(new MyFavoritesResponse([]));

        public Func<Guid, Guid, Task> Add { get; set; } = (_, _) => Task.CompletedTask;

        public Func<Guid, Guid, Task> Remove { get; set; } = (_, _) => Task.CompletedTask;

        public int ListCalls { get; private set; }

        public List<(Guid UserId, Guid BarberProfileId)> AddCalls { get; } = [];

        public List<(Guid UserId, Guid BarberProfileId)> RemoveCalls { get; } = [];

        public Task<MyFavoritesResponse> GetFavoritesAsync(
            CancellationToken cancellationToken = default)
        {
            ListCalls++;

            return List();
        }

        public Task AddFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default)
        {
            AddCalls.Add((userId, barberProfileId));

            return Add(userId, barberProfileId);
        }

        public Task RemoveFavoriteAsync(
            Guid userId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default)
        {
            RemoveCalls.Add((userId, barberProfileId));

            return Remove(userId, barberProfileId);
        }
    }

    /// <summary>
    /// Подменённое хранилище пары токенов.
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
    /// Собранный переключатель: сессия, кэш, ридер и подменённые клиенты.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        public Harness(
            InMemoryLocalCache? cache = null,
            FakeClock? clock = null,
            FakeConnectivity? connectivity = null,
            bool authenticated = true,
            bool online = true,
            bool withReader = true)
        {
            Time = clock ?? new FakeClock(Now);
            Connectivity = connectivity ?? new FakeConnectivity { IsOnline = online };
            Cache = cache ?? new InMemoryLocalCache(Time);

            if (authenticated)
            {
                Store.Tokens = new StoredTokens("access-1", "refresh-1");
            }

            Session = new TokenSession(Store);
            Reader = new OfflineReader(Cache, Connectivity, Time);
            Toggle = new BarberFavoriteToggle(
                Favorites,
                Account,
                Session,
                withReader ? Reader : null);
        }

        public FakeClock Time { get; }

        public FakeConnectivity Connectivity { get; }

        public InMemoryLocalCache Cache { get; }

        public FakeAccountApi Account { get; } = new();

        public FakeFavoritesApi Favorites { get; } = new();

        public FakeTokenStore Store { get; } = new();

        public TokenSession Session { get; }

        public OfflineReader Reader { get; }

        public BarberFavoriteToggle Toggle { get; }

        /// <summary>
        /// Выключает сеть и заставляет подменённые API падать транспортом: так видно, что
        /// переключатель не трогает сеть там, где ждёт кэш.
        /// </summary>
        public void GoOffline()
        {
            Connectivity.IsOnline = false;
            Account.Me = () => Task.FromException<MeResponse>(new HttpRequestException("offline"));
            Favorites.List = () => Task.FromException<MyFavoritesResponse>(
                new HttpRequestException("offline"));
            Favorites.Add = (_, _) => Task.FromException(new HttpRequestException("offline"));
            Favorites.Remove = (_, _) => Task.FromException(new HttpRequestException("offline"));
        }

        /// <summary>
        /// Включает сеть и возвращает свежие ответы: пометка обязана погаснуть.
        /// </summary>
        public void GoOnline()
        {
            Connectivity.IsOnline = true;
            Account.Me = () => Task.FromResult(MeResponse());
            Favorites.List = () => Task.FromResult(new MyFavoritesResponse([]));
            Favorites.Add = (_, _) => Task.CompletedTask;
            Favorites.Remove = (_, _) => Task.CompletedTask;
        }

        public void Dispose() => Session.Dispose();
    }
}
