using System.Text;
using System.Text.Json;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Владелец очереди: JWT <c>sub</c>, кэш этапа 1, онлайн <c>/me</c> и смена поколения сессии.
/// </summary>
public sealed class OutboxOwnerProviderTests
{
    private static readonly Guid OwnerId = Guid.Parse("9e900000-0000-4000-8000-000000000001");
    private static readonly Guid OtherOwnerId = Guid.Parse("9e900000-0000-4000-8000-000000000002");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetOwnerIdAsync_ValidJwtSub_ReturnsSubjectWithoutOnlineCall()
    {
        var harness = new Harness();
        await harness.Session.AdoptAsync(
            new StoredTokens(Jwt(OwnerId), "refresh"));

        var owner = await harness.Provider.GetOwnerIdAsync();

        Assert.Equal(OwnerId, owner);
        Assert.Equal(0, harness.Account.MeCalls);
        Assert.Equal(OwnerId.ToString("N"), await harness.Store.GetMetaAsync(
            SqliteOutboxStore.OwnerIdMetaKey));
    }

    [Fact]
    public async Task GetOwnerIdAsync_BrokenJwt_FallsBackToCachedAuthMe()
    {
        var harness = new Harness();
        await harness.Session.AdoptAsync(new StoredTokens("not-a-jwt", "refresh"));
        await harness.Cache.WriteAsync(
            CacheKeys.User(CacheKeys.AuthMe),
            Me(OwnerId));

        var owner = await harness.Provider.GetOwnerIdAsync();

        Assert.Equal(OwnerId, owner);
        Assert.Equal(0, harness.Account.MeCalls);
    }

    [Fact]
    public async Task GetOwnerIdAsync_JwtWithoutSub_FallsBackToCachedProfile()
    {
        var harness = new Harness();
        await harness.Session.AdoptAsync(
            new StoredTokens(JwtWithoutSub(), "refresh"));
        await harness.Cache.WriteAsync(
            CacheKeys.User(CacheKeys.Me),
            Profile(OtherOwnerId));

        var owner = await harness.Provider.GetOwnerIdAsync();

        Assert.Equal(OtherOwnerId, owner);
        Assert.Equal(0, harness.Account.MeCalls);
    }

    [Fact]
    public async Task GetOwnerIdAsync_AuthMeCachePreferredOverProfileCache()
    {
        var harness = new Harness();
        await harness.Session.AdoptAsync(new StoredTokens("not-a-jwt", "refresh"));
        await harness.Cache.WriteAsync(
            CacheKeys.User(CacheKeys.AuthMe),
            Me(OwnerId));
        await harness.Cache.WriteAsync(
            CacheKeys.User(CacheKeys.Me),
            Profile(OtherOwnerId));

        var owner = await harness.Provider.GetOwnerIdAsync();

        Assert.Equal(OwnerId, owner);
    }

    [Fact]
    public async Task GetOwnerIdAsync_NoCache_ReadsOnlineAndCachesAuthMe()
    {
        var harness = new Harness();
        await harness.Session.AdoptAsync(new StoredTokens("not-a-jwt", "refresh"));
        harness.Account.Me = _ => Task.FromResult(Me(OwnerId));

        var owner = await harness.Provider.GetOwnerIdAsync();

        Assert.Equal(OwnerId, owner);
        Assert.Equal(1, harness.Account.MeCalls);

        var cached = await harness.Cache.ReadAsync<MeResponse>(
            CacheKeys.User(CacheKeys.AuthMe));

        Assert.NotNull(cached);
        Assert.Equal(OwnerId, cached!.Value.Id);
    }

    [Fact]
    public async Task GetOwnerIdAsync_OnlineFailure_ReturnsNullWithoutCaching()
    {
        var harness = new Harness();
        await harness.Session.AdoptAsync(new StoredTokens("not-a-jwt", "refresh"));
        harness.Account.Me = _ => Task.FromException<MeResponse>(
            new HttpRequestException("offline"));

        Assert.Null(await harness.Provider.GetOwnerIdAsync());

        harness.Account.Me = _ => Task.FromResult(Me(OwnerId));

        Assert.Equal(OwnerId, await harness.Provider.GetOwnerIdAsync());
        Assert.Equal(2, harness.Account.MeCalls);
    }

    [Fact]
    public async Task GetOwnerIdAsync_SessionGenerationChanged_ResolvesNewOwner()
    {
        var harness = new Harness();
        await harness.Session.AdoptAsync(
            new StoredTokens(Jwt(OwnerId), "refresh"));

        Assert.Equal(OwnerId, await harness.Provider.GetOwnerIdAsync());

        await harness.Session.ClearAsync();

        Assert.Null(await harness.Provider.GetOwnerIdAsync());
        Assert.Equal(string.Empty, await harness.Store.GetMetaAsync(
            SqliteOutboxStore.OwnerIdMetaKey));

        await harness.Session.AdoptAsync(
            new StoredTokens(Jwt(OtherOwnerId), "refresh2"));

        Assert.Equal(OtherOwnerId, await harness.Provider.GetOwnerIdAsync());
        Assert.Equal(OtherOwnerId.ToString("N"), await harness.Store.GetMetaAsync(
            SqliteOutboxStore.OwnerIdMetaKey));
    }

    [Fact]
    public async Task GetOwnerIdAsync_NoSession_ReturnsNullAndIgnoresCache()
    {
        var harness = new Harness();
        await harness.Cache.WriteAsync(
            CacheKeys.User(CacheKeys.AuthMe),
            Me(OwnerId));

        Assert.Null(await harness.Provider.GetOwnerIdAsync());
        Assert.Equal(0, harness.Account.MeCalls);
        Assert.Equal(string.Empty, await harness.Store.GetMetaAsync(
            SqliteOutboxStore.OwnerIdMetaKey));
    }

    [Fact]
    public async Task GetOwnerIdAsync_OfflineWithoutTokenOrCache_DoesNotCallAccount()
    {
        var harness = new Harness();
        harness.Connectivity.IsOnline = false;
        await harness.Session.AdoptAsync(new StoredTokens("not-a-jwt", "refresh"));

        Assert.Null(await harness.Provider.GetOwnerIdAsync());
        Assert.Equal(0, harness.Account.MeCalls);
    }

    [Fact]
    public async Task GetOwnerIdAsync_SameGeneration_ReusesCachedOwner()
    {
        var harness = new Harness();
        await harness.Session.AdoptAsync(
            new StoredTokens(Jwt(OwnerId), "refresh"));

        Assert.Equal(OwnerId, await harness.Provider.GetOwnerIdAsync());
        Assert.Equal(OwnerId, await harness.Provider.GetOwnerIdAsync());
        Assert.Equal(0, harness.Account.MeCalls);
    }

    private static MeResponse Me(Guid id) =>
        new(id, "user@example.com", "Customer", null, true);

    private static MyProfileResponse Profile(Guid id) =>
        new(
            id,
            "user@example.com",
            "Имя",
            "Фамилия",
            null,
            null,
            UserRole.Customer,
            null,
            true,
            false,
            Now,
            null,
            false,
            PhotoModerationStatus.Approved,
            null,
            Now,
            TelegramUsername: null,
            IsTelegramUsernameVerified: false,
            MaxUsername: null);

    private static string Jwt(Guid id) => JwtPayload(
        JsonSerializer.Serialize(new Dictionary<string, string> { ["sub"] = id.ToString() }));

    private static string JwtWithoutSub() =>
        JwtPayload("""{"name":"user"}""");

    private static string JwtPayload(string json)
    {
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        return "eyJhbGciOiJIUzI1NiJ9." + encoded + ".signature";
    }

    private sealed class Harness
    {
        public Harness()
        {
            Session = new TokenSession(new FakeTokenStore());
            Cache = new InMemoryLocalCache(Clock);
            Provider = new OutboxOwnerProvider(
                Session,
                Cache,
                Account,
                Store,
                Clock,
                Connectivity);
        }

        public TokenSession Session { get; }

        public FixedTimeProvider Clock { get; } = new(Now);

        public InMemoryLocalCache Cache { get; }

        public FakeAccountApi Account { get; } = new();

        public InMemoryOutboxStore Store { get; } = new();

        public FakeConnectivity Connectivity { get; } = new();

        public OutboxOwnerProvider Provider { get; }
    }

    private sealed class FakeConnectivity : IConnectivity
    {
        public bool IsOnline { get; set; } = true;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
