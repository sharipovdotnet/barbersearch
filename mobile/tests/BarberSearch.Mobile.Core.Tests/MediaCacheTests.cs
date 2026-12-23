using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using BarberSearch.Mobile.Core.Media;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Файловый медиа-кэш: попадание/промах, TTL, LRU, проверка содержимого, single-flight и
/// предзагрузка без настоящей сети.
/// </summary>
public sealed class MediaCacheTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly byte[] PngSignature =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
    ];

    private readonly List<string> _directories = [];
    private readonly MutableTimeProvider _time = new(Now);

    public void Dispose()
    {
        foreach (var directory in _directories)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception)
            {
                // Временный каталог мог остаться занятым: это не влияет на результат теста.
            }
        }
    }

    [Fact]
    public async Task GetAsync_FirstCall_DownloadsAndCachesFile()
    {
        var body = PngBytes();
        var handler = new StubHttpMessageHandler(body);
        var (cache, root) = CreateCache(handler);
        const string url = "https://cdn.example.test/media/avatar.png";

        var entry = await cache.GetAsync(url);

        Assert.NotNull(entry);
        Assert.Equal(url, entry!.Url);
        Assert.Equal(body.Length, entry.Bytes);
        Assert.True(File.Exists(entry.LocalPath));
        Assert.Equal(1, handler.Calls);

        var stats = await cache.GetStatsAsync();

        Assert.Equal(0, stats.Hits);

        var index = await File.ReadAllTextAsync(Path.Combine(root, "index.json"));
        Assert.Contains("keyHash", index, StringComparison.Ordinal);
        Assert.DoesNotContain("avatar.png", index, StringComparison.Ordinal);
        Assert.DoesNotContain("http", index, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetAsync_SecondCall_UsesCacheWithoutNetwork()
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var (cache, _) = CreateCache(handler);
        const string url = "https://cdn.example.test/media/avatar.png";

        var first = await cache.GetAsync(url);
        var second = await cache.GetAsync(url);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first!.LocalPath, second!.LocalPath);
        Assert.Equal(1, handler.Calls);

        var stats = await cache.GetStatsAsync();
        Assert.Equal(1, stats.Hits);
        Assert.Equal(1, stats.Misses);
        Assert.Equal(1, stats.Entries);
    }

    [Fact]
    public async Task GetAsync_Offline_CachedFileIsReadWithoutNetwork()
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var connectivity = new FakeConnectivity();
        var (cache, _) = CreateCache(handler, connectivity);
        const string url = "https://cdn.example.test/media/avatar.png";

        var first = await cache.GetAsync(url);
        connectivity.IsOnline = false;
        var second = await cache.GetAsync(url);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first!.LocalPath, second!.LocalPath);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task GetAsync_Offline_UncachedUrlMakesNoNetworkAttempt()
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var connectivity = new FakeConnectivity { IsOnline = false };
        var (cache, _) = CreateCache(handler, connectivity);

        var entry = await cache.GetAsync("https://cdn.example.test/media/avatar.png");

        Assert.Null(entry);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task GetAsync_NoStoreResponse_IsNotCached()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(ImageResponse(PngBytes(), noStore: true)));
        var (cache, root) = CreateCache(handler);

        var entry = await cache.GetAsync("https://cdn.example.test/media/avatar.png");

        Assert.Null(entry);
        Assert.Equal(1, handler.Calls);
        AssertNoFiles(root);
    }

    [Fact]
    public async Task GetAsync_NonImageContentType_IsNotCached()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(ImageResponse(PngBytes(), contentType: "text/plain")));
        var (cache, root) = CreateCache(handler);

        var entry = await cache.GetAsync("https://cdn.example.test/media/avatar.png");

        Assert.Null(entry);
        Assert.Equal(1, handler.Calls);
        AssertNoFiles(root);
    }

    [Fact]
    public async Task GetAsync_InvalidMagic_IsNotCached()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(ImageResponse(Encoding.UTF8.GetBytes("not an image"))));
        var (cache, root) = CreateCache(handler);

        var entry = await cache.GetAsync("https://cdn.example.test/media/avatar.png");

        Assert.Null(entry);
        Assert.Equal(1, handler.Calls);
        AssertNoFiles(root);
    }

    [Fact]
    public async Task GetAsync_OversizedResponse_IsNotCached()
    {
        var handler = new StubHttpMessageHandler(PngBytes(32));
        var (cache, root) = CreateCache(handler, options: new MediaCacheOptions(
            MaxBytes: 1024,
            MaxEntries: 10,
            MaxEntryBytes: 8));

        var entry = await cache.GetAsync("https://cdn.example.test/media/big.png");

        Assert.Null(entry);
        Assert.Equal(1, handler.Calls);
        AssertNoFiles(root);
    }

    [Fact]
    public async Task GetAsync_ExpiredEntry_DeletesFileAndCountsMiss()
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var connectivity = new FakeConnectivity();
        var (cache, _) = CreateCache(handler, connectivity);
        const string url = "https://cdn.example.test/media/old.png";

        var first = await cache.GetAsync(url);
        Assert.NotNull(first);

        _time.Advance(TimeSpan.FromDays(31));
        connectivity.IsOnline = false;

        var entry = await cache.GetAsync(url);
        var stats = await cache.GetStatsAsync();

        Assert.Null(entry);
        Assert.False(File.Exists(first!.LocalPath));
        Assert.Equal(0, stats.Entries);
        Assert.Equal(2, stats.Misses);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task GetAsync_LruByCount_EvictsOldestEntry()
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var connectivity = new FakeConnectivity();
        var (cache, root) = CreateCache(handler, connectivity, new MediaCacheOptions(
            MaxBytes: 1024 * 1024,
            MaxEntries: 2,
            MaxEntryBytes: 1024));
        const string firstUrl = "https://cdn.example.test/media/a.png";
        const string secondUrl = "https://cdn.example.test/media/b.png";
        const string thirdUrl = "https://cdn.example.test/media/c.png";

        var first = await cache.GetAsync(firstUrl);
        _time.Advance(TimeSpan.FromMinutes(1));
        var second = await cache.GetAsync(secondUrl);
        _time.Advance(TimeSpan.FromMinutes(1));
        var third = await cache.GetAsync(thirdUrl);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotNull(third);
        Assert.Equal(3, Directory.GetFiles(root).Length);

        connectivity.IsOnline = false;
        Assert.Null(await cache.GetAsync(firstUrl));
        Assert.NotNull(await cache.GetAsync(secondUrl));
        Assert.NotNull(await cache.GetAsync(thirdUrl));
    }

    [Fact]
    public async Task GetAsync_LruByBytes_EvictsLeastRecentlyUsed()
    {
        var handler = new StubHttpMessageHandler(PngBytes(8));
        var connectivity = new FakeConnectivity();
        var (cache, root) = CreateCache(handler, connectivity, new MediaCacheOptions(
            MaxBytes: 16,
            MaxEntries: 10,
            MaxEntryBytes: 8));
        const string firstUrl = "https://cdn.example.test/media/a.png";
        const string secondUrl = "https://cdn.example.test/media/b.png";
        const string thirdUrl = "https://cdn.example.test/media/c.png";

        await cache.GetAsync(firstUrl);
        _time.Advance(TimeSpan.FromMinutes(1));
        await cache.GetAsync(secondUrl);
        _time.Advance(TimeSpan.FromMinutes(1));
        await cache.GetAsync(firstUrl);
        _time.Advance(TimeSpan.FromMinutes(1));
        await cache.GetAsync(thirdUrl);

        Assert.Equal(3, Directory.GetFiles(root).Length);

        connectivity.IsOnline = false;
        Assert.NotNull(await cache.GetAsync(firstUrl));
        Assert.Null(await cache.GetAsync(secondUrl));
        Assert.NotNull(await cache.GetAsync(thirdUrl));
    }

    [Fact]
    public async Task GetAsync_CorruptFile_RemovesEntryAndRejectsWhenOffline()
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var connectivity = new FakeConnectivity();
        var (cache, _) = CreateCache(handler, connectivity);
        const string url = "https://cdn.example.test/media/avatar.png";

        var first = await cache.GetAsync(url);
        Assert.NotNull(first);
        await File.WriteAllBytesAsync(first!.LocalPath, Encoding.UTF8.GetBytes("corrupted!"));
        connectivity.IsOnline = false;

        var entry = await cache.GetAsync(url);
        var stats = await cache.GetStatsAsync();

        Assert.Null(entry);
        Assert.False(File.Exists(first.LocalPath));
        Assert.Equal(0, stats.Entries);
    }

    [Fact]
    public async Task GetAsync_CorruptIndex_StartsEmptyAndDeletesOrphans()
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var connectivity = new FakeConnectivity();
        var (cache, root) = CreateCache(handler, connectivity);
        const string url = "https://cdn.example.test/media/avatar.png";

        var first = await cache.GetAsync(url);
        Assert.NotNull(first);
        await File.WriteAllTextAsync(
            Path.Combine(root, "index.json"),
            "{ not valid json",
            Encoding.UTF8);

        var offline = new FakeConnectivity { IsOnline = false };
        var offlineHandler = new StubHttpMessageHandler(PngBytes());
        using var offlineClient = new HttpClient(offlineHandler)
        {
            Timeout = TimeSpan.FromSeconds(10),
        };
        using var reopened = new FileMediaCache(_time, root, offlineClient, offline);
        var entry = await reopened.GetAsync(url);

        Assert.Null(entry);
        Assert.False(File.Exists(first!.LocalPath));
        Assert.Equal(0, offlineHandler.Calls);
    }

    [Fact]
    public async Task GetAsync_MissingIndex_DeletesOrphanFiles()
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var connectivity = new FakeConnectivity();
        var (cache, root) = CreateCache(handler, connectivity);
        const string url = "https://cdn.example.test/media/avatar.png";

        var first = await cache.GetAsync(url);
        Assert.NotNull(first);
        File.Delete(Path.Combine(root, "index.json"));

        var offline = new FakeConnectivity { IsOnline = false };
        var offlineHandler = new StubHttpMessageHandler(PngBytes());
        using var offlineClient = new HttpClient(offlineHandler)
        {
            Timeout = TimeSpan.FromSeconds(10),
        };
        using var reopened = new FileMediaCache(_time, root, offlineClient, offline);
        var entry = await reopened.GetAsync(url);

        Assert.Null(entry);
        Assert.False(File.Exists(first!.LocalPath));
        Assert.Equal(0, offlineHandler.Calls);
    }

    [Fact]
    public async Task GetAsync_ConcurrentSameUrl_DownloadsOnce()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new StubHttpMessageHandler(async (_, _) =>
        {
            started.TrySetResult();
            await release.Task;

            return ImageResponse(PngBytes());
        });
        var (cache, _) = CreateCache(handler);
        const string url = "https://cdn.example.test/media/avatar.png";

        var first = cache.GetAsync(url);
        await started.Task;
        var second = cache.GetAsync(url);
        release.SetResult();

        var entries = await Task.WhenAll(first, second);

        Assert.Equal(1, handler.Calls);
        Assert.NotNull(entries[0]);
        Assert.NotNull(entries[1]);
        Assert.Equal(entries[0]!.LocalPath, entries[1]!.LocalPath);
    }

    [Fact]
    public async Task PrefetchAsync_DuplicateUrls_DownloadsEachOnce()
    {
        var calls = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            calls.AddOrUpdate(request.RequestUri!.AbsoluteUri, 1, (_, count) => count + 1);

            return Task.FromResult(ImageResponse(PngBytes()));
        });
        var (cache, _) = CreateCache(handler);
        const string firstUrl = "https://cdn.example.test/media/a.png";
        const string secondUrl = "https://cdn.example.test/media/b.png";

        await cache.PrefetchAsync([firstUrl, firstUrl, secondUrl]);

        Assert.Equal(1, calls[firstUrl]);
        Assert.Equal(1, calls[secondUrl]);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task PrefetchAsync_AlreadyCached_SkipsNetwork()
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var (cache, _) = CreateCache(handler);
        const string url = "https://cdn.example.test/media/avatar.png";

        await cache.GetAsync(url);
        await cache.PrefetchAsync([url]);

        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task PrefetchAsync_ManyUrls_LimitsConcurrencyToTwo()
    {
        var current = 0;
        var maximum = 0;
        var handler = new StubHttpMessageHandler(async (_, cancellationToken) =>
        {
            var running = Interlocked.Increment(ref current);

            while (true)
            {
                var observed = Volatile.Read(ref maximum);

                if (running <= observed || Interlocked.CompareExchange(ref maximum, running, observed) == observed)
                {
                    break;
                }
            }

            await Task.Delay(25, cancellationToken);
            Interlocked.Decrement(ref current);

            return ImageResponse(PngBytes());
        });
        var (cache, _) = CreateCache(handler);
        var urls = Enumerable.Range(0, 6)
            .Select(index => $"https://cdn.example.test/media/{index}.png")
            .ToArray();

        await cache.PrefetchAsync(urls);

        Assert.InRange(maximum, 1, 2);
        Assert.Equal(6, handler.Calls);
    }

    [Fact]
    public async Task PrefetchAsync_NetworkFailure_DoesNotThrow()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("offline")));
        var (cache, _) = CreateCache(handler);

        await cache.PrefetchAsync(["https://cdn.example.test/media/avatar.png"]);

        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task InvalidateAsync_CachedUrl_RemovesFileAndEntry()
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var connectivity = new FakeConnectivity();
        var (cache, _) = CreateCache(handler, connectivity);
        const string url = "https://cdn.example.test/media/avatar.png";

        var entry = await cache.GetAsync(url);
        Assert.NotNull(entry);

        await cache.InvalidateAsync(url);
        connectivity.IsOnline = false;
        var after = await cache.GetAsync(url);
        var stats = await cache.GetStatsAsync();

        Assert.Null(after);
        Assert.False(File.Exists(entry!.LocalPath));
        Assert.Equal(0, stats.Entries);
    }

    [Fact]
    public async Task ClearAsync_CachedFiles_RemovesEverythingAndKeepsStats()
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var connectivity = new FakeConnectivity();
        var (cache, root) = CreateCache(handler, connectivity);

        await cache.GetAsync("https://cdn.example.test/media/a.png");
        await cache.GetAsync("https://cdn.example.test/media/b.png");
        await cache.GetAsync("https://cdn.example.test/media/a.png");
        await cache.ClearAsync();

        connectivity.IsOnline = false;

        Assert.Null(await cache.GetAsync("https://cdn.example.test/media/a.png"));
        Assert.Empty(Directory.GetFiles(root));

        var stats = await cache.GetStatsAsync();
        Assert.Equal(0, stats.Entries);
        Assert.Equal(0, stats.Bytes);
        Assert.Equal(1, stats.Hits);
        Assert.Equal(3, stats.Misses);
    }

    [Fact]
    public async Task GetStatsAsync_AfterHitAndMiss_ReportsCountersAndLimits()
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var (cache, _) = CreateCache(handler, options: new MediaCacheOptions(
            MaxBytes: 4096,
            MaxEntries: 10,
            MaxEntryBytes: 2048));
        const string url = "https://cdn.example.test/media/avatar.png";

        await cache.GetAsync(url);
        await cache.GetAsync(url);

        var stats = await cache.GetStatsAsync();

        Assert.Equal(1, stats.Entries);
        Assert.Equal(PngBytes().Length, stats.Bytes);
        Assert.Equal(4096, stats.MaxBytes);
        Assert.Equal(1, stats.Hits);
        Assert.Equal(1, stats.Misses);
        Assert.Equal(0, stats.Evictions);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("ftp://cdn.example.test/media/avatar.png")]
    [InlineData("/media/avatar.png")]
    public async Task GetAsync_InvalidUrl_ThrowsArgumentException(string url)
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var (cache, _) = CreateCache(handler);

        await Assert.ThrowsAsync<ArgumentException>(() => cache.GetAsync(url));
    }

    [Fact]
    public async Task PrefetchAsync_InvalidUrl_ThrowsArgumentException()
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var (cache, _) = CreateCache(handler);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            cache.PrefetchAsync(["https://cdn.example.test/media/a.png", "not-a-url"]));
    }

    [Fact]
    public async Task GetAsync_CanceledToken_Throws()
    {
        var handler = new StubHttpMessageHandler(PngBytes());
        var (cache, _) = CreateCache(handler);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cache.GetAsync("https://cdn.example.test/media/avatar.png", cts.Token));
    }

    [Fact]
    public async Task GetAsync_CanceledDuringDownload_ThrowsWithoutBreakingLaterFetch()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new StubHttpMessageHandler(async (_, _) =>
        {
            started.TrySetResult();
            await release.Task;

            return ImageResponse(PngBytes());
        });
        var (cache, _) = CreateCache(handler);
        const string url = "https://cdn.example.test/media/avatar.png";
        using var cts = new CancellationTokenSource();

        var pending = cache.GetAsync(url, cts.Token);
        await started.Task;
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        release.SetResult();
        var entry = await cache.GetAsync(url);

        Assert.NotNull(entry);
        Assert.Equal(1, handler.Calls);
    }

    private (FileMediaCache Cache, string Root) CreateCache(
        StubHttpMessageHandler handler,
        FakeConnectivity? connectivity = null,
        MediaCacheOptions? options = null,
        IOfflineDiagnostics? diagnostics = null)
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "klipp-media-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        _directories.Add(root);

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10),
        };

        var cache = new FileMediaCache(
            _time,
            root,
            client,
            connectivity ?? new FakeConnectivity(),
            diagnostics,
            options);

        return (cache, root);
    }

    private static byte[] PngBytes(int length = 16)
    {
        var bytes = new byte[length];
        var copy = Math.Min(PngSignature.Length, bytes.Length);

        Array.Copy(PngSignature, bytes, copy);

        for (var index = copy; index < bytes.Length; index++)
        {
            bytes[index] = (byte)index;
        }

        return bytes;
    }

    private static void AssertNoFiles(string root)
    {
        if (Directory.Exists(root))
        {
            Assert.Empty(Directory.GetFiles(root));
        }
    }

    private static HttpResponseMessage ImageResponse(
        byte[] body,
        string contentType = "image/png",
        bool noStore = false)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(body),
        };

        response.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);

        if (noStore)
        {
            response.Headers.CacheControl = new CacheControlHeaderValue
            {
                NoStore = true,
            };
        }

        return response;
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;
        private int _calls;

        public StubHttpMessageHandler(byte[] body)
            : this((_, _) => Task.FromResult(ImageResponse(body)))
        {
        }

        public StubHttpMessageHandler(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) =>
            _handler = handler;

        public int Calls => Volatile.Read(ref _calls);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);

            return _handler(request, cancellationToken);
        }
    }

    private sealed class FakeConnectivity : IConnectivity
    {
        public bool IsOnline { get; set; } = true;

        public event EventHandler? Changed;

        public void Set(bool isOnline)
        {
            if (IsOnline == isOnline)
            {
                return;
            }

            IsOnline = isOnline;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;

        public override long GetTimestamp() => _now.UtcTicks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }
}
