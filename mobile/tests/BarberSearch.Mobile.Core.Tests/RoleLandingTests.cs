using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки стартовых маршрутов по роли и выбора вкладки.
/// </summary>
/// <remarks>
/// Маршрут — подсказка приложению: мастеру нужен кабинет, администратору — хаб, клиенту —
/// «Поиск». Отдельно проверяется нормализация адреса Shell: состояние навигации приходит с
/// разным числом слешей и может нести строку запроса, а корень вкладки нельзя путать с
/// дочерней страницей.
/// </remarks>
public sealed class RoleLandingRoutesTests
{
    [Fact]
    public void SearchTab_Value_IsAbsoluteSearchRoute()
    {
        Assert.Equal("//search", RoleLandingRoutes.SearchTab);
    }

    [Fact]
    public void ProfileTab_Value_IsAbsoluteProfileRoute()
    {
        Assert.Equal("//profile", RoleLandingRoutes.ProfileTab);
    }

    [Theory]
    [InlineData(UserRole.Barber, "//profile/barber-cabinet")]
    [InlineData(UserRole.Admin, "//profile/admin")]
    public void RouteFor_WorkingRole_ReturnsExactRoute(UserRole role, string expected)
    {
        Assert.Equal(expected, RoleLandingRoutes.RouteFor(role));
    }

    [Fact]
    public void RouteFor_Customer_ReturnsNull()
    {
        Assert.Null(RoleLandingRoutes.RouteFor(UserRole.Customer));
    }

    [Fact]
    public void RouteFor_UndefinedRole_ReturnsNull()
    {
        Assert.Null(RoleLandingRoutes.RouteFor((UserRole)999));
    }

    [Fact]
    public void RouteFor_NullProfile_ReturnsNull()
    {
        Assert.Null(RoleLandingRoutes.RouteFor((MyProfileResponse?)null));
    }

    [Theory]
    [InlineData(UserRole.Barber, "//profile/barber-cabinet")]
    [InlineData(UserRole.Admin, "//profile/admin")]
    [InlineData(UserRole.Customer, null)]
    public void RouteFor_ProfileWithRole_ReturnsRoleRoute(UserRole role, string? expected)
    {
        Assert.Equal(expected, RoleLandingRoutes.RouteFor(ProfileOf(role)));
    }

    [Theory]
    [InlineData("//profile", "//profile")]
    [InlineData("/profile", "//profile")]
    [InlineData("//profile/", "//profile")]
    [InlineData("//profile?x=1", "//profile")]
    [InlineData("//profile#section", "//profile")]
    [InlineData("//profile/?x=1", "//profile")]
    [InlineData("profile", "//profile")]
    [InlineData("  //profile  ", "//profile")]
    [InlineData("//profile", "//profile/")]
    [InlineData("//profile", "//profile?x=1")]
    public void IsAtTab_TabRootWithEquivalentShapes_ReturnsTrue(string location, string tabRoute)
    {
        Assert.True(RoleLandingRoutes.IsAtTab(location, tabRoute));
    }

    [Theory]
    [InlineData("//profile/barber-cabinet", "//profile")]
    [InlineData("//profile/admin", "//profile")]
    [InlineData("//profile/barber-cabinet/barber-statistics", "//profile")]
    [InlineData("//profile/barber-cabinet?x=1", "//profile")]
    [InlineData("//PROFILE", "//profile")]
    [InlineData("//profile", "//PROFILE")]
    [InlineData("//profilee", "//profile")]
    [InlineData("//search", "//profile")]
    [InlineData("//", "//profile")]
    [InlineData("//profile", "//")]
    public void IsAtTab_NotExactlyTabRoot_ReturnsFalse(string location, string tabRoute)
    {
        Assert.False(RoleLandingRoutes.IsAtTab(location, tabRoute));
    }

    [Theory]
    [InlineData(null, "//profile")]
    [InlineData("", "//profile")]
    [InlineData("   ", "//profile")]
    [InlineData("//profile", null)]
    [InlineData("//profile", "")]
    [InlineData("//profile", "   ")]
    [InlineData(null, null)]
    public void IsAtTab_MissingLocationOrTabRoute_ReturnsFalse(string? location, string? tabRoute)
    {
        Assert.False(RoleLandingRoutes.IsAtTab(location, tabRoute!));
    }

    private static MyProfileResponse ProfileOf(UserRole role) =>
        new(
            Guid.CreateVersion7(),
            "mobile-test@barbersearch.test",
            "Ева",
            "Клиентова",
            null,
            null,
            role,
            null,
            true,
            false,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            null,
            false,
            PhotoModerationStatus.Approved,
            null,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            TelegramUsername: null,
            IsTelegramUsernameVerified: false,
            MaxUsername: null);
}

/// <summary>
/// Проверки планировщика стартового экрана: холодный запуск и вход.
/// </summary>
/// <remarks>
/// Холодный запуск не должен ходить в сеть — иначе экран сдвинулся бы вслед за поздним
/// ответом; вход, наоборот, читает <c>GET api/users/me</c> через офлайн-читалку. Сбой любого
/// шага обязан давать <c>null</c>: подсказка о стартовом экране не имеет права сломать запуск.
/// </remarks>
public sealed class RoleLandingPlannerTests
{
    private static string ProfileKey => CacheKeys.User(CacheKeys.Me);

    [Fact]
    public async Task PlanStartupAsync_UnauthenticatedWithCachedBarber_ReturnsNull()
    {
        var harness = new Harness(authenticated: false);
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf(UserRole.Barber));

        var route = await harness.Planner.PlanStartupAsync();

        Assert.Null(route);
        Assert.Equal(0, harness.Offline.Calls);
        Assert.Equal(0, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task PlanStartupAsync_AuthenticatedWithCachedBarber_ReturnsCabinetRoute()
    {
        var harness = new Harness();
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf(UserRole.Barber));

        var route = await harness.Planner.PlanStartupAsync();

        Assert.Equal("//profile/barber-cabinet", route);
        Assert.Equal(0, harness.Offline.Calls);
        Assert.Equal(0, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task PlanStartupAsync_AuthenticatedWithCachedAdmin_ReturnsAdminRoute()
    {
        var harness = new Harness();
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf(UserRole.Admin));

        var route = await harness.Planner.PlanStartupAsync();

        Assert.Equal("//profile/admin", route);
        Assert.Equal(0, harness.Offline.Calls);
        Assert.Equal(0, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task PlanStartupAsync_AuthenticatedWithCachedCustomer_ReturnsNull()
    {
        var harness = new Harness();
        await harness.Cache.WriteAsync(ProfileKey, ProfileOf(UserRole.Customer));

        var route = await harness.Planner.PlanStartupAsync();

        Assert.Null(route);
        Assert.Equal(0, harness.Offline.Calls);
        Assert.Equal(0, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task PlanStartupAsync_AuthenticatedWithoutCache_ReturnsNull()
    {
        var harness = new Harness();

        var route = await harness.Planner.PlanStartupAsync();

        Assert.Null(route);
        Assert.Equal(0, harness.Offline.Calls);
        Assert.Equal(0, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task PlanStartupAsync_CachedEntryWithoutProfile_ReturnsNull()
    {
        var harness = new Harness();
        await harness.Cache.WriteAsync<MyProfileResponse?>(ProfileKey, null);

        var route = await harness.Planner.PlanStartupAsync();

        Assert.Null(route);
        Assert.Equal(0, harness.Offline.Calls);
        Assert.Equal(0, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task PlanStartupAsync_CacheThrows_ReturnsNull()
    {
        var harness = new Harness(cache: new ThrowingLocalCache());

        var route = await harness.Planner.PlanStartupAsync();

        Assert.Null(route);
        Assert.Equal(0, harness.Offline.Calls);
    }

    [Fact]
    public async Task PlanStartupAsync_SessionReadThrows_ReturnsNull()
    {
        var harness = new Harness(
            store: new FakeTokenStore
            {
                ReadFailure = new IOException("Хранилище токенов недоступно."),
            });

        var route = await harness.Planner.PlanStartupAsync();

        Assert.Null(route);
    }

    [Fact]
    public async Task PlanSessionStartAsync_Unauthenticated_ReturnsNull()
    {
        var harness = new Harness(authenticated: false);
        harness.AccountApi.Profile = () => Task.FromResult(ProfileOf(UserRole.Barber));

        var route = await harness.Planner.PlanSessionStartAsync();

        Assert.Null(route);
        Assert.Equal(0, harness.Offline.Calls);
        Assert.Equal(0, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task PlanSessionStartAsync_ProfileBarber_ReturnsCabinetRoute()
    {
        var harness = new Harness();
        harness.AccountApi.Profile = () => Task.FromResult(ProfileOf(UserRole.Barber));

        var route = await harness.Planner.PlanSessionStartAsync();

        Assert.Equal("//profile/barber-cabinet", route);
        Assert.Equal(1, harness.AccountApi.ProfileCalls);
        Assert.Equal(ProfileKey, harness.Offline.LastKey);
        Assert.Equal(CacheDurations.UserData, harness.Offline.LastMaxAge);
    }

    [Fact]
    public async Task PlanSessionStartAsync_ProfileAdmin_ReturnsAdminRoute()
    {
        var harness = new Harness();
        harness.AccountApi.Profile = () => Task.FromResult(ProfileOf(UserRole.Admin));

        var route = await harness.Planner.PlanSessionStartAsync();

        Assert.Equal("//profile/admin", route);
        Assert.Equal(1, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task PlanSessionStartAsync_ProfileCustomer_ReturnsNull()
    {
        var harness = new Harness();
        harness.AccountApi.Profile = () => Task.FromResult(ProfileOf(UserRole.Customer));

        var route = await harness.Planner.PlanSessionStartAsync();

        Assert.Null(route);
        Assert.Equal(1, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task PlanSessionStartAsync_ProfileRequestThrows_ReturnsNull()
    {
        var harness = new Harness();
        harness.AccountApi.Profile = () =>
            Task.FromException<MyProfileResponse>(new HttpRequestException("Сеть недоступна."));

        var route = await harness.Planner.PlanSessionStartAsync();

        Assert.Null(route);
        Assert.Equal(1, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task PlanSessionStartAsync_OfflineReaderThrows_ReturnsNull()
    {
        var offline = new FakeOfflineReader
        {
            Failure = new HttpRequestException("Нет связи и сохранённого профиля нет."),
        };
        var harness = new Harness(offline: offline);

        var route = await harness.Planner.PlanSessionStartAsync();

        Assert.Null(route);
        Assert.Equal(1, harness.Offline.Calls);
    }

    [Fact]
    public async Task PlanSessionStartAsync_SessionReadThrows_ReturnsNull()
    {
        var harness = new Harness(
            store: new FakeTokenStore
            {
                ReadFailure = new IOException("Хранилище токенов недоступно."),
            });

        var route = await harness.Planner.PlanSessionStartAsync();

        Assert.Null(route);
        Assert.Equal(0, harness.Offline.Calls);
    }

    private static MyProfileResponse ProfileOf(UserRole role) =>
        new(
            Guid.CreateVersion7(),
            "mobile-test@barbersearch.test",
            "Ева",
            "Клиентова",
            null,
            null,
            role,
            null,
            true,
            false,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            null,
            false,
            PhotoModerationStatus.Approved,
            null,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            TelegramUsername: null,
            IsTelegramUsernameVerified: false,
            MaxUsername: null);

    /// <summary>
    /// Собранный планировщик: настоящая сессия над поддельным хранилищем токенов, кэш в памяти
    /// и поддельные ридер и API аккаунта.
    /// </summary>
    private sealed class Harness
    {
        public Harness(
            bool authenticated = true,
            ILocalCache? cache = null,
            FakeTokenStore? store = null,
            FakeAccountApi? accountApi = null,
            FakeOfflineReader? offline = null)
        {
            Store = store ?? new FakeTokenStore
            {
                Tokens = authenticated ? new StoredTokens("access-1", "refresh-1") : null,
            };
            Cache = cache ?? new InMemoryLocalCache();
            Offline = offline ?? new FakeOfflineReader();
            AccountApi = accountApi ?? new FakeAccountApi();
            Session = new TokenSession(Store);
            Planner = new RoleLandingPlanner(Session, Cache, Offline, AccountApi);
        }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public ILocalCache Cache { get; }

        public FakeOfflineReader Offline { get; }

        public FakeAccountApi AccountApi { get; }

        public RoleLandingPlanner Planner { get; }
    }

    /// <summary>
    /// Подменённое хранилище пары токенов с возможностью отказать в чтении.
    /// </summary>
    private sealed class FakeTokenStore : ITokenStore
    {
        public StoredTokens? Tokens { get; set; }

        public Exception? ReadFailure { get; set; }

        public Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default) =>
            ReadFailure is not null
                ? Task.FromException<StoredTokens?>(ReadFailure)
                : Task.FromResult(Tokens);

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
    /// Офлайн-читалка, которая запоминает ключ и срок жизни и позволяет задать отказ.
    /// </summary>
    private sealed class FakeOfflineReader : IOfflineReader
    {
        public Exception? Failure { get; set; }

        public int Calls { get; private set; }

        public string? LastKey { get; private set; }

        public TimeSpan LastMaxAge { get; private set; }

        public async Task<OfflineResult<T>> ReadAsync<T>(
            string key,
            Func<CancellationToken, Task<T>> fetchAsync,
            TimeSpan maxAge,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastKey = key;
            LastMaxAge = maxAge;

            if (Failure is not null)
            {
                throw Failure;
            }

            var value = await fetchAsync(cancellationToken).ConfigureAwait(false);

            return new OfflineResult<T>(value, false, null);
        }
    }

    /// <summary>
    /// Клиент аккаунта, который отдаёт заданный профиль и считает обращения.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public int ProfileCalls { get; private set; }

        public Func<Task<MyProfileResponse>> Profile { get; set; } = () =>
            Task.FromResult(ProfileOf(UserRole.Customer));

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Стартовый экран не проверяет сессию через /auth/me.");

        public Task<MyProfileResponse> GetMyProfileAsync(CancellationToken cancellationToken = default)
        {
            ProfileCalls++;

            return Profile();
        }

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
            throw new NotSupportedException("Стартовый экран не сохраняет профиль.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Стартовый экран не меняет пароль.");

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Стартовый экран не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Стартовый экран не отправляет письмо подтверждения.");
    }

    /// <summary>
    /// Хранилище, чьё чтение всегда падает: проверяется, что сбой кэша не ломает запуск.
    /// </summary>
    private sealed class ThrowingLocalCache : ILocalCache
    {
        public Task<CacheEntry<T>?> ReadAsync<T>(
            string key,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Хранилище недоступно.");

        public Task WriteAsync<T>(
            string key,
            T value,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест читает кэш, но не пишет в него.");

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест не удаляет записи.");

        public Task ClearUserDataAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест не очищает пользовательские данные.");

        public Task<int> RemoveOlderThanAsync(
            string? keyPrefix,
            TimeSpan maxAge,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Тест не чистит старые записи.");
    }
}
