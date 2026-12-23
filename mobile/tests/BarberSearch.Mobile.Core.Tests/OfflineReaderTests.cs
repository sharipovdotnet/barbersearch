using System.Net;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Ридер офлайн-чтения: когда он идёт в сеть, когда отдаёт кэш и что пробрасывает наверх.
/// </summary>
/// <remarks>
/// Кэш в памяти и фиксированные часы: проверяется решение ридера, а не файловая система.
/// Сетевая подсказка управляется тестом, а сбой запроса изображается заранее созданным
/// исключением — экран смотрит именно на его тип и код, поэтому исключение должно дойти до
/// него без подмены.
/// </remarks>
public sealed class OfflineReaderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    private const string Key = "public:test";

    [Fact]
    public async Task ReadAsync_OnlineSuccess_ReturnsFreshValueAndWritesCache()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);
        var reader = new OfflineReader(cache, new FakeConnectivity(), clock);
        var fetchCalls = 0;

        var result = await reader.ReadAsync(
            Key,
            _ =>
            {
                fetchCalls++;
                return Task.FromResult("fresh");
            },
            MaxAge);

        Assert.Equal("fresh", result.Value);
        Assert.False(result.FromCache);
        Assert.Null(result.SavedAt);
        Assert.Equal(1, fetchCalls);

        var entry = await cache.ReadAsync<string>(Key);

        Assert.NotNull(entry);
        Assert.Equal("fresh", entry!.Value);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task ReadAsync_OnlineSuccess_DoesNotReadCache()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new ThrowingReadCache();
        var reader = new OfflineReader(cache, new FakeConnectivity(), clock);

        var result = await reader.ReadAsync(Key, _ => Task.FromResult("fresh"), MaxAge);

        Assert.Equal("fresh", result.Value);
        Assert.False(result.FromCache);
    }

    [Fact]
    public async Task ReadAsync_OfflineWithValidCache_ReturnsCacheWithoutFetching()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);

        await cache.WriteAsync(Key, "cached");

        var reader = new OfflineReader(cache, new FakeConnectivity { IsOnline = false }, clock);
        var fetchCalls = 0;

        var result = await reader.ReadAsync(
            Key,
            _ =>
            {
                fetchCalls++;
                return Task.FromResult("fresh");
            },
            MaxAge);

        Assert.Equal("cached", result.Value);
        Assert.True(result.FromCache);
        Assert.Equal(Now, result.SavedAt);
        Assert.Equal(0, fetchCalls);
    }

    [Fact]
    public async Task ReadAsync_OfflineWithoutCache_ThrowsTransportWithoutFetching()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);
        var reader = new OfflineReader(cache, new FakeConnectivity { IsOnline = false }, clock);
        var fetchCalls = 0;

        await Assert.ThrowsAsync<HttpRequestException>(() => reader.ReadAsync(
            Key,
            _ =>
            {
                fetchCalls++;
                return Task.FromResult("fresh");
            },
            MaxAge));

        Assert.Equal(0, fetchCalls);
    }

    [Fact]
    public async Task ReadAsync_OfflineWithExpiredCache_ThrowsTransport()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);

        await cache.WriteAsync(Key, "cached");
        clock.Now = Now + MaxAge + TimeSpan.FromSeconds(1);

        var reader = new OfflineReader(cache, new FakeConnectivity { IsOnline = false }, clock);

        await Assert.ThrowsAsync<HttpRequestException>(() => reader.ReadAsync(
            Key,
            _ => Task.FromResult("fresh"),
            MaxAge));
    }

    [Fact]
    public async Task ReadAsync_TransportFailureWithCache_ReturnsCached()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);

        await cache.WriteAsync(Key, "cached");

        var reader = new OfflineReader(cache, new FakeConnectivity(), clock);

        var result = await reader.ReadAsync(
            Key,
            _ => Task.FromException<string>(new HttpRequestException("offline")),
            MaxAge);

        Assert.Equal("cached", result.Value);
        Assert.True(result.FromCache);
        Assert.Equal(Now, result.SavedAt);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task ReadAsync_RetryableServerFailureWithCache_ReturnsCached(HttpStatusCode status)
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);

        await cache.WriteAsync(Key, "cached");

        var reader = new OfflineReader(cache, new FakeConnectivity(), clock);
        var failure = Failure(status);

        var result = await reader.ReadAsync(
            Key,
            _ => Task.FromException<string>(failure),
            MaxAge);

        Assert.Equal("cached", result.Value);
        Assert.True(result.FromCache);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task ReadAsync_TerminalFailureWithCache_RethrowsOriginal(HttpStatusCode status)
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);

        await cache.WriteAsync(Key, "cached");

        var reader = new OfflineReader(cache, new FakeConnectivity(), clock);
        var failure = Failure(status);

        var caught = await Assert.ThrowsAsync<BarberSearchApiException>(() => reader.ReadAsync(
            Key,
            _ => Task.FromException<string>(failure),
            MaxAge));

        Assert.Same(failure, caught);
    }

    [Fact]
    public async Task ReadAsync_OfflineWithCachedNull_ReturnsNullValueFromCache()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);

        await cache.WriteAsync<string?>(Key, null);

        var reader = new OfflineReader(cache, new FakeConnectivity { IsOnline = false }, clock);

        var result = await reader.ReadAsync<string?>(
            Key,
            _ => Task.FromResult<string?>("fresh"),
            MaxAge);

        Assert.Null(result.Value);
        Assert.True(result.FromCache);
        Assert.Equal(Now, result.SavedAt);
    }

    [Fact]
    public async Task ReadAsync_TimeoutWithLiveToken_ReturnsCached()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);

        await cache.WriteAsync(Key, "cached");

        var reader = new OfflineReader(cache, new FakeConnectivity(), clock);

        var result = await reader.ReadAsync(
            Key,
            _ => Task.FromException<string>(new OperationCanceledException("timeout")),
            MaxAge);

        Assert.Equal("cached", result.Value);
        Assert.True(result.FromCache);
    }

    [Fact]
    public async Task ReadAsync_CanceledBeforeFetch_ThrowsCancellationWithoutFetching()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);

        await cache.WriteAsync(Key, "cached");

        var reader = new OfflineReader(cache, new FakeConnectivity(), clock);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var fetchCalls = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(
            Key,
            _ =>
            {
                fetchCalls++;
                return Task.FromResult("fresh");
            },
            MaxAge,
            cancellation.Token));

        Assert.Equal(0, fetchCalls);
    }

    [Fact]
    public async Task ReadAsync_CanceledDuringFetch_RethrowsCancellationNotCache()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);

        await cache.WriteAsync(Key, "cached");

        var reader = new OfflineReader(cache, new FakeConnectivity(), clock);

        using var cancellation = new CancellationTokenSource();
        var failure = new OperationCanceledException(cancellation.Token);

        var caught = await Assert.ThrowsAsync<OperationCanceledException>(() => reader.ReadAsync(
            Key,
            _ =>
            {
                cancellation.Cancel();
                return Task.FromException<string>(failure);
            },
            MaxAge,
            cancellation.Token));

        Assert.Same(failure, caught);
    }

    [Fact]
    public async Task ReadAsync_CacheWriteFailure_DoesNotBreakRead()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new FailingWriteCache();
        var reader = new OfflineReader(cache, new FakeConnectivity(), clock);

        var result = await reader.ReadAsync(Key, _ => Task.FromResult("fresh"), MaxAge);

        Assert.Equal("fresh", result.Value);
        Assert.False(result.FromCache);
    }

    [Fact]
    public async Task ReadAsync_TransportFailureWithCacheReadFailure_RethrowsTransport()
    {
        var clock = new FixedTimeProvider(Now);
        var reader = new OfflineReader(new ThrowingReadCache(), new FakeConnectivity(), clock);
        var failure = new HttpRequestException("offline");

        var caught = await Assert.ThrowsAsync<HttpRequestException>(() => reader.ReadAsync(
            Key,
            _ => Task.FromException<string>(failure),
            MaxAge));

        Assert.Same(failure, caught);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ReadAsync_NonPositiveMaxAge_ThrowsArgumentOutOfRange(int seconds)
    {
        var clock = new FixedTimeProvider(Now);
        var reader = new OfflineReader(new InMemoryLocalCache(clock), new FakeConnectivity(), clock);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => reader.ReadAsync(
            Key,
            _ => Task.FromResult("fresh"),
            TimeSpan.FromSeconds(seconds)));
    }

    private static BarberSearchApiException Failure(HttpStatusCode status) =>
        new(status, "failure", [], new Dictionary<string, string[]>());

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

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// Кэш, чтение которого всегда падает: проверяет, что ридер не читает диск до сбоя сети
    /// и переживает сбой чтения как промах.
    /// </summary>
    private sealed class ThrowingReadCache : ILocalCache
    {
        public Task<CacheEntry<T>?> ReadAsync<T>(string key, CancellationToken cancellationToken = default) =>
            Task.FromException<CacheEntry<T>?>(new InvalidOperationException("cache read failed"));

        public Task WriteAsync<T>(string key, T value, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ClearUserDataAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<int> RemoveOlderThanAsync(
            string? keyPrefix,
            TimeSpan maxAge,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }

    /// <summary>
    /// Кэш, запись которого всегда падает: успешное чтение из сети не должно от этого страдать.
    /// </summary>
    private sealed class FailingWriteCache : ILocalCache
    {
        public Task<CacheEntry<T>?> ReadAsync<T>(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult<CacheEntry<T>?>(null);

        public Task WriteAsync<T>(string key, T value, CancellationToken cancellationToken = default) =>
            Task.FromException(new InvalidOperationException("cache write failed"));

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ClearUserDataAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<int> RemoveOlderThanAsync(
            string? keyPrefix,
            TimeSpan maxAge,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }
}
