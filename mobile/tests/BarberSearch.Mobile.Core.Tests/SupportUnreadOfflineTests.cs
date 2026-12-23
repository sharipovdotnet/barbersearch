using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Contracts.SupportRequests.CreateSupportRequest;
using BarberSearch.Contracts.SupportRequests.SendSupportMessage;
using BarberSearch.Mobile.Core.Api.Support;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Support;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Счётчик непрочитанных поддержки с локальным кэшем: офлайн отдаёт сохранённое число,
/// промах кэша и терминальный отказ, как и раньше, гасят бейдж, а сессия другого
/// пользователя не получает чужое число.
/// </summary>
/// <remarks>
/// Используются настоящий <see cref="OfflineReader"/> и кэш в памяти: проверяется связка
/// сервиса с ридером (ключ, срок жизни, запись на успехе), а не подмена ридера. Часы
/// фиксированы, сеть управляется тестом, поэтому проверка не зависит от машины и сети.
/// </remarks>
public sealed class SupportUnreadOfflineTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
    private const int CachedCount = 5;

    /// <summary>
    /// Ключ, под которым счётчик хранится в пользовательском пространстве кэша.
    /// </summary>
    private static string CacheKey => CacheKeys.User(CacheKeys.SupportUnread);

    [Fact]
    public async Task RefreshAsync_OfflineWithCachedCount_AppliesSavedCountWithoutRequest()
    {
        using var harness = new OfflineHarness(online: false);
        await harness.Cache.WriteAsync(CacheKey, CachedCount);
        harness.Api.Unread = _ => Task.FromException<int>(OfflineFailure());
        var changed = 0;
        harness.Service.Changed += (_, _) => changed++;

        await harness.Service.RefreshAsync();
        await harness.Service.RefreshAsync();

        Assert.Equal(CachedCount, harness.Service.Count);
        Assert.True(harness.Service.HasUnread);
        Assert.Equal("5", harness.Service.BadgeText);
        Assert.Equal(0, harness.Api.UnreadCalls);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task RefreshAsync_OfflineWithoutCachedCount_StaysZeroWithoutThrowing()
    {
        using var harness = new OfflineHarness(online: false);
        harness.Api.Unread = _ => Task.FromException<int>(OfflineFailure());
        var changed = 0;
        harness.Service.Changed += (_, _) => changed++;

        var exception = await Record.ExceptionAsync(() => harness.Service.RefreshAsync());

        Assert.Null(exception);
        Assert.Equal(0, harness.Service.Count);
        Assert.False(harness.Service.HasUnread);
        Assert.Equal(string.Empty, harness.Service.BadgeText);
        Assert.Equal(0, harness.Api.UnreadCalls);
        Assert.Equal(0, changed);
    }

    [Fact]
    public async Task RefreshAsync_OnlineSuccess_WritesCountToUserCache()
    {
        using var harness = new OfflineHarness();
        harness.Api.Unread = _ => Task.FromResult(4);

        await harness.Service.RefreshAsync();

        Assert.Equal(4, harness.Service.Count);
        Assert.Equal(1, harness.Api.UnreadCalls);

        var entry = await harness.Cache.ReadAsync<int>(CacheKey);

        Assert.NotNull(entry);
        Assert.Equal(4, entry!.Value);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task RefreshAsync_OnlineTransportFailureWithCachedCount_AppliesSavedCount()
    {
        using var harness = new OfflineHarness();
        await harness.Cache.WriteAsync(CacheKey, CachedCount);
        harness.Api.Unread = _ => Task.FromException<int>(
            new HttpRequestException("Connection refused"));

        await harness.Service.RefreshAsync();

        Assert.Equal(CachedCount, harness.Service.Count);
        Assert.Equal("5", harness.Service.BadgeText);
        Assert.Equal(1, harness.Api.UnreadCalls);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task RefreshAsync_TerminalFailureWithCachedCount_DoesNotApplySavedCount(
        HttpStatusCode status)
    {
        using var harness = new OfflineHarness();
        await harness.Cache.WriteAsync(CacheKey, CachedCount);
        harness.Api.Unread = _ => Task.FromException<int>(SupportTestData.ApiError(status));

        await harness.Service.RefreshAsync();

        Assert.Equal(0, harness.Service.Count);
        Assert.False(harness.Service.HasUnread);
        Assert.Equal(string.Empty, harness.Service.BadgeText);
        Assert.Equal(1, harness.Api.UnreadCalls);
    }

    [Fact]
    public async Task RefreshAsync_OnlineThenOffline_ServesLastSuccessfulCountWithoutRequest()
    {
        using var harness = new OfflineHarness();
        harness.Api.Unread = _ => Task.FromResult(3);
        await harness.Service.RefreshAsync();
        Assert.Equal(3, harness.Service.Count);

        harness.Connectivity.IsOnline = false;
        harness.Api.Unread = _ => Task.FromException<int>(OfflineFailure());

        await harness.Service.RefreshAsync();

        Assert.Equal(3, harness.Service.Count);
        Assert.Equal("3", harness.Service.BadgeText);
        Assert.Equal(1, harness.Api.UnreadCalls);
    }

    [Fact]
    public async Task RefreshAsync_OfflineWithExpiredCachedCount_StaysZeroWithoutRequest()
    {
        using var harness = new OfflineHarness(online: false);
        await harness.Cache.WriteAsync(CacheKey, CachedCount);
        harness.Clock.Now = Now + CacheDurations.UserData + TimeSpan.FromSeconds(1);
        harness.Api.Unread = _ => Task.FromException<int>(OfflineFailure());

        await harness.Service.RefreshAsync();

        Assert.Equal(0, harness.Service.Count);
        Assert.Equal(string.Empty, harness.Service.BadgeText);
        Assert.Equal(0, harness.Api.UnreadCalls);
    }

    [Fact]
    public async Task RefreshAsync_WithoutOfflineReader_SuccessIsNotCachedAndApplied()
    {
        using var harness = new OfflineHarness(withOffline: false);
        harness.Api.Unread = _ => Task.FromResult(6);

        await harness.Service.RefreshAsync();

        Assert.Equal(6, harness.Service.Count);
        Assert.Equal("6", harness.Service.BadgeText);
        Assert.Equal(1, harness.Api.UnreadCalls);
        Assert.Null(await harness.Cache.ReadAsync<int>(CacheKey));
    }

    [Fact]
    public async Task RefreshAsync_WithoutOfflineReader_FailureIgnoresCachedCountAndClearsBadge()
    {
        using var harness = new OfflineHarness(online: false, withOffline: false);
        await harness.Cache.WriteAsync(CacheKey, CachedCount);
        harness.Api.Unread = _ => Task.FromException<int>(
            new HttpRequestException("Connection refused"));

        await harness.Service.RefreshAsync();

        Assert.Equal(0, harness.Service.Count);
        Assert.Equal(string.Empty, harness.Service.BadgeText);
        Assert.Equal(1, harness.Api.UnreadCalls);
    }

    [Fact]
    public async Task RefreshAsync_WithoutSession_DoesNotReadCachedCount()
    {
        using var harness = new OfflineHarness(authenticated: false, online: false);
        await harness.Cache.WriteAsync(CacheKey, CachedCount);
        harness.Api.Unread = _ => Task.FromException<int>(
            new InvalidOperationException("Без сессии запрос не уходит."));

        await harness.Service.RefreshAsync();

        Assert.Equal(0, harness.Service.Count);
        Assert.Equal(0, harness.Api.UnreadCalls);

        var entry = await harness.Cache.ReadAsync<int>(CacheKey);

        Assert.NotNull(entry);
        Assert.Equal(CachedCount, entry!.Value);
    }

    [Fact]
    public async Task RefreshAsync_AfterSessionEnd_NextOfflineSessionDoesNotSeePreviousCount()
    {
        using var harness = new OfflineHarness(online: false, withCleaner: true);
        await harness.Cache.WriteAsync(CacheKey, CachedCount);
        harness.Api.Unread = _ => Task.FromException<int>(OfflineFailure());
        await harness.Service.RefreshAsync();
        Assert.Equal(CachedCount, harness.Service.Count);

        await harness.Session.ClearAsync();

        Assert.Equal(0, harness.Service.Count);
        Assert.Null(await harness.Cache.ReadAsync<int>(CacheKey));

        await harness.Session.ApplyAsync(SupportTestData.Pair("next"));
        await harness.Service.RefreshAsync();

        Assert.Equal(0, harness.Service.Count);
        Assert.Equal(string.Empty, harness.Service.BadgeText);
        Assert.Equal(0, harness.Api.UnreadCalls);
    }

    [Fact]
    public async Task RefreshAsync_SessionSwitchesWhileCachedReadInFlight_DiscardsOldCount()
    {
        var clock = new FixedClock(Now);
        var inner = new InMemoryLocalCache(clock);
        var cache = new SnapshotThenGateCache(inner);
        var connectivity = new SwitchableConnectivity { IsOnline = false };
        var store = new FakeSupportTokenStore
        {
            Tokens = new StoredTokens("access-old", "refresh-old"),
        };
        using var session = new TokenSession(store, new SessionCacheCleaner(inner));
        var api = new OfflineSupportApi();
        var reader = new OfflineReader(cache, connectivity, clock);
        using var service = new SupportUnreadService(api, session, reader);

        await inner.WriteAsync(CacheKey, CachedCount);

        var refresh = service.RefreshAsync();
        await cache.Entered.Task;

        await session.ClearAsync();
        await session.ApplyAsync(SupportTestData.Pair("next"));

        cache.Release();
        await refresh;

        Assert.Equal(0, service.Count);
        Assert.False(service.HasUnread);
        Assert.Equal(string.Empty, service.BadgeText);
        Assert.Equal(0, api.UnreadCalls);
    }

    [Fact]
    public async Task RefreshAsync_SessionSwitchesWhileNetworkRequestInFlight_DoesNotCacheOldCount()
    {
        var clock = new FixedClock(Now);
        var cache = new InMemoryLocalCache(clock);
        var store = new FakeSupportTokenStore
        {
            Tokens = new StoredTokens("access-old", "refresh-old"),
        };
        using var session = new TokenSession(store, new SessionCacheCleaner(cache));
        var api = new OfflineSupportApi();
        var reader = new OfflineReader(cache, new SwitchableConnectivity(), clock);
        using var service = new SupportUnreadService(api, session, reader);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        api.Unread = _ =>
        {
            calls++;

            if (calls == 1)
            {
                entered.TrySetResult();

                return gate.Task;
            }

            return Task.FromResult(2);
        };

        var refresh = service.RefreshAsync();
        await entered.Task;

        await session.ClearAsync();
        await session.ApplyAsync(SupportTestData.Pair("next"));

        gate.SetResult(5);
        await refresh;

        Assert.Equal(2, service.Count);
        Assert.Equal(2, api.UnreadCalls);

        var entry = await cache.ReadAsync<int>(CacheKey);

        Assert.NotNull(entry);
        Assert.Equal(2, entry!.Value);
    }

    private static InvalidOperationException OfflineFailure() =>
        new("Сеть в офлайне звать нельзя.");

    /// <summary>
    /// Собранный сервис с кэшем в памяти, ридером, управляемой сетью и часами.
    /// </summary>
    private sealed class OfflineHarness : IDisposable
    {
        public OfflineHarness(
            bool authenticated = true,
            bool online = true,
            bool withOffline = true,
            bool withCleaner = false)
        {
            if (authenticated)
            {
                Store.Tokens = new StoredTokens("access-unread-offline", "refresh-unread-offline");
            }

            Clock = new FixedClock(Now);
            Cache = new InMemoryLocalCache(Clock);
            Connectivity = new SwitchableConnectivity { IsOnline = online };
            Session = withCleaner
                ? new TokenSession(Store, new SessionCacheCleaner(Cache))
                : new TokenSession(Store);

            var reader = new OfflineReader(Cache, Connectivity, Clock);
            Service = new SupportUnreadService(Api, Session, withOffline ? reader : null);
        }

        public OfflineSupportApi Api { get; } = new();

        public FakeSupportTokenStore Store { get; } = new();

        public FixedClock Clock { get; }

        public InMemoryLocalCache Cache { get; }

        public SwitchableConnectivity Connectivity { get; }

        public TokenSession Session { get; }

        public SupportUnreadService Service { get; }

        public void Dispose()
        {
            Service.Dispose();
            Session.Dispose();
        }
    }

    /// <summary>
    /// Подменённый клиент поддержки: считает чтения счётчика и отдаёт заданный ответ.
    /// </summary>
    private sealed class OfflineSupportApi : ISupportApi
    {
        public int UnreadCalls { get; private set; }

        public Func<CancellationToken, Task<int>> Unread { get; set; } = _ => Task.FromResult(0);

        public Task<SupportRequestDetailResponse?> GetActiveRequestAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Счётчику нужно только число непрочитанных.");

        public Task<PagedResponse<SupportRequestSummaryResponse>> GetRequestsAsync(
            string? cursor = null,
            int pageSize = SupportText.HistoryPageSize,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Счётчику нужно только число непрочитанных.");

        public Task<SupportRequestDetailResponse> CreateRequestAsync(
            CreateSupportRequestRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Счётчику нужно только число непрочитанных.");

        public Task<SupportRequestDetailResponse> GetRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Счётчику нужно только число непрочитанных.");

        public Task<SupportMessageResponse> SendMessageAsync(
            Guid requestId,
            SendSupportMessageRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Счётчику нужно только число непрочитанных.");

        public Task MarkReadAsync(Guid requestId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Счётчику нужно только число непрочитанных.");

        public Task<int> GetUnreadCountAsync(CancellationToken cancellationToken = default)
        {
            UnreadCalls++;

            return Unread(cancellationToken);
        }
    }

    /// <summary>
    /// Сетевая подсказка, которой управляет тест.
    /// </summary>
    private sealed class SwitchableConnectivity : IConnectivity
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

    /// <summary>
    /// Кэш, который отдаёт чтению уже снятую запись только по команде теста.
    /// </summary>
    /// <remarks>
    /// Нужен, чтобы запоздалое чтение кэша прежней сессии пришло уже после её очистки и
    /// входа нового пользователя: так проверяется защита поколением сессии, а не порядок
    /// вызовов. Очистка при этом идёт во внутренний кэш и снятую запись не трогает.
    /// </remarks>
    private sealed class SnapshotThenGateCache : ILocalCache
    {
        private readonly ILocalCache _inner;
        private readonly TaskCompletionSource _gate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SnapshotThenGateCache(ILocalCache inner) => _inner = inner;

        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<CacheEntry<T>?> ReadAsync<T>(
            string key,
            CancellationToken cancellationToken = default)
        {
            var entry = await _inner.ReadAsync<T>(key, cancellationToken).ConfigureAwait(false);

            if (entry is not null)
            {
                Entered.TrySetResult();
                await _gate.Task.ConfigureAwait(false);
            }

            return entry;
        }

        public Task WriteAsync<T>(string key, T value, CancellationToken cancellationToken = default) =>
            _inner.WriteAsync(key, value, cancellationToken);

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) =>
            _inner.RemoveAsync(key, cancellationToken);

        public Task ClearUserDataAsync(CancellationToken cancellationToken = default) =>
            _inner.ClearUserDataAsync(cancellationToken);

        public Task<int> RemoveOlderThanAsync(
            string? keyPrefix,
            TimeSpan maxAge,
            CancellationToken cancellationToken = default) =>
            _inner.RemoveOlderThanAsync(keyPrefix, maxAge, cancellationToken);

        public void Release() => _gate.TrySetResult();
    }
}
