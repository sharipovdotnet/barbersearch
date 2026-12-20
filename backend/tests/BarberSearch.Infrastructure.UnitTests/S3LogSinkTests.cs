using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using BarberSearch.Web.Deployment;
using Serilog;
using Serilog.Core;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Проверяет S3-sink без сети: формат NDJSON, ключ объекта, батчи по размеру и времени,
/// ретраи, переполнение очереди и остановку с недоступным хранилищем.
/// </summary>
/// <remarks>
/// Транспорт подменён хранилищем в памяти. Тестовый конструктор <see cref="S3LogSink"/>
/// получает короткие интервалы, поэтому ожидания ограничены несколькими секундами и не
/// зависят от фиксированных пауз.
/// </remarks>
public class S3LogSinkTests
{
    private static readonly TimeSpan WAIT_TIMEOUT = TimeSpan.FromSeconds(5);

    [Fact]
    public void Emit_WritesGzippedNdjsonObjectWithKeyAndProperties()
    {
        var store = new FakeS3LogObjectStore();
        var settings = CreateSettings();

        using var sink = CreateSink(store, settings, flushInterval: TimeSpan.FromHours(1));
        using var logger = CreateLogger(sink);

        logger
            .ForContext<S3LogSinkTests>()
            .ForContext("RequestPath", "/api/salons")
            .Information("Запрос завершён {StatusCode}", 200);

        sink.Dispose();

        var upload = Assert.Single(store.Objects);
        AssertObjectKey(upload.Key);
        Assert.Equal(0L, sink.FailedBatches);
        Assert.Equal(0L, sink.DroppedEvents);

        var payload = Decompress(upload.Content);
        var lines = ReadNdjsonLines(payload);
        var line = Assert.Single(lines);

        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;

        Assert.True(root.TryGetProperty("@t", out _));
        Assert.Contains(
            "Запрос завершён",
            root.GetProperty("@mt").GetString() ?? string.Empty,
            StringComparison.Ordinal);
        Assert.Equal(200, root.GetProperty("StatusCode").GetInt32());
        Assert.Equal(typeof(S3LogSinkTests).FullName, root.GetProperty("SourceContext").GetString());
        Assert.Equal("/api/salons", root.GetProperty("RequestPath").GetString());
    }

    [Fact]
    public void Emit_EmitsOneNdjsonLinePerEvent_WithoutExtraNewlines()
    {
        var store = new FakeS3LogObjectStore();
        var settings = CreateSettings();

        using var sink = CreateSink(store, settings, flushInterval: TimeSpan.FromHours(1));
        using var logger = CreateLogger(sink);

        logger.Information("First event");
        logger.Information("Second event");

        sink.Dispose();

        var payload = Decompress(Assert.Single(store.Objects).Content);
        var text = Encoding.UTF8.GetString(payload);

        // Парсер NDJSON считает строкой каждое JSON-событие: пустая строка между событиями
        // (двойной перевод строки после каждого события) нарушает контракт.
        Assert.DoesNotContain("\n\n", text, StringComparison.Ordinal);
        Assert.Equal(2, text.Count(character => character == '\n'));
    }

    [Fact]
    public void Emit_SplitsBatchByMaxBatchBytes()
    {
        const int maxBatchBytes = 2048;

        var store = new FakeS3LogObjectStore();
        var settings = CreateSettings(maxBatchBytes: maxBatchBytes);

        using var sink = CreateSink(store, settings, flushInterval: TimeSpan.FromHours(1));
        using var logger = CreateLogger(sink);

        for (var index = 0; index < 6; index++)
        {
            logger.Information("Event {Index} {Payload}", index, new string('x', 800));
        }

        sink.Dispose();

        Assert.True(store.Objects.Length >= 2, "The batch must be split by MaxBatchBytes.");

        var eventCount = 0;

        foreach (var upload in store.Objects)
        {
            AssertObjectKey(upload.Key);

            var payload = Decompress(upload.Content);
            Assert.True(
                payload.Length <= maxBatchBytes,
                "A batch must not exceed MaxBatchBytes.");

            eventCount += ReadNdjsonLines(payload).Length;
        }

        Assert.Equal(6, eventCount);
        Assert.Equal(0L, sink.FailedBatches);
    }

    [Fact]
    public async Task Emit_GroupsEventsIntoBatchByFlushInterval()
    {
        var store = new FakeS3LogObjectStore();
        var settings = CreateSettings();

        using var sink = CreateSink(
            store,
            settings,
            flushInterval: TimeSpan.FromMilliseconds(100));
        using var logger = CreateLogger(sink);

        for (var index = 0; index < 3; index++)
        {
            logger.Information("Event {Index}", index);
        }

        await WaitForAsync(
            () => store.Objects.Sum(upload => CountLines(upload.Content)) == 3,
            "three events to be flushed by the interval");

        Assert.Contains(store.Objects, upload => CountLines(upload.Content) > 1);
        Assert.Equal(0L, sink.FailedBatches);
    }

    [Fact]
    public void Upload_RetriesUntilSuccess_AndReusesSameKey()
    {
        const int maxAttempts = 3;

        var store = new FakeS3LogObjectStore(failuresRemaining: maxAttempts - 1);
        var settings = CreateSettings(maxAttempts: maxAttempts);

        using var sink = CreateSink(store, settings, flushInterval: TimeSpan.FromHours(1));
        using var logger = CreateLogger(sink);

        logger.Information("Retry event");

        sink.Dispose();

        Assert.Equal(maxAttempts, store.AttemptKeys.Length);
        Assert.Single(store.AttemptKeys.Distinct(StringComparer.Ordinal));

        var upload = Assert.Single(store.Objects);
        Assert.Equal(store.AttemptKeys[0], upload.Key);
        Assert.Equal(0L, sink.FailedBatches);
    }

    [Fact]
    public async Task Upload_AfterAllAttemptsFail_DropsBatchAndKeepsAcceptingEvents()
    {
        const int maxAttempts = 2;

        var store = new FakeS3LogObjectStore(failuresRemaining: maxAttempts);
        var settings = CreateSettings(maxAttempts: maxAttempts);

        using var sink = CreateSink(
            store,
            settings,
            flushInterval: TimeSpan.FromMilliseconds(50));
        using var logger = CreateLogger(sink);

        logger.Information("Lost event");

        await WaitForAsync(
            () => sink.FailedBatches == 1 && store.AttemptKeys.Length == maxAttempts,
            "the first batch to fail after all attempts");

        Assert.Empty(store.Objects);
        Assert.Single(store.AttemptKeys.Distinct(StringComparer.Ordinal));

        logger.Information("Next event");

        sink.Dispose();

        var upload = Assert.Single(store.Objects);
        AssertObjectKey(upload.Key);
        Assert.Single(ReadNdjsonLines(Decompress(upload.Content)));
        Assert.Equal(maxAttempts + 1, store.AttemptKeys.Length);
        Assert.Equal(1L, sink.FailedBatches);
    }

    [Fact]
    public void Dispose_FlushesBufferedEvents_IsIdempotent_AndEmitAfterDisposeIsIgnored()
    {
        var store = new FakeS3LogObjectStore();
        var settings = CreateSettings();

        using var sink = CreateSink(store, settings, flushInterval: TimeSpan.FromHours(1));
        using var logger = CreateLogger(sink);

        logger.Information("Buffered one");
        logger.Information("Buffered two");

        sink.Dispose();

        var upload = Assert.Single(store.Objects);
        Assert.Equal(2, ReadNdjsonLines(Decompress(upload.Content)).Length);

        Assert.Null(Record.Exception(() => sink.Dispose()));
        Assert.Null(Record.Exception(() => logger.Information("After dispose")));

        Assert.Single(store.Objects);
    }

    [Fact]
    public async Task Emit_WhenQueueIsFull_DropsEventsWithoutBlockingOrThrowing()
    {
        const int maxQueueSize = 10;

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new FakeS3LogObjectStore();
        store.BlockPuts(gate.Task);

        var settings = CreateSettings(maxQueueSize: maxQueueSize);

        using var sink = CreateSink(
            store,
            settings,
            flushInterval: TimeSpan.FromMilliseconds(20));
        using var logger = CreateLogger(sink);

        try
        {
            logger.Information("Blocked first batch");

            await WaitForAsync(
                () => store.AttemptCount >= 1,
                "the first batch to reach the store");

            var emitTask = Task.Run(() =>
            {
                for (var index = 0; index < maxQueueSize * 5; index++)
                {
                    logger.Information("Overflow {Index}", index);
                }
            });

            await emitTask.WaitAsync(WAIT_TIMEOUT);

            // Воркер занят первым батчем, поэтому очередь вмещает ровно MaxQueueSize событий,
            // а остальные отбрасываются без блокировки потока логирования.
            Assert.Equal((long)(maxQueueSize * 4), sink.DroppedEvents);
        }
        finally
        {
            gate.TrySetResult();
        }
    }

    [Fact]
    public async Task Dispose_WhenStoreHangs_ReturnsWithoutThrowing()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new FakeS3LogObjectStore();
        store.BlockPuts(gate.Task);

        var settings = CreateSettings();

        using var sink = CreateSink(
            store,
            settings,
            flushInterval: TimeSpan.FromMilliseconds(20),
            shutdownTimeout: TimeSpan.FromMilliseconds(100));
        using var logger = CreateLogger(sink);

        try
        {
            logger.Information("Hanging upload");

            await WaitForAsync(
                () => store.AttemptCount >= 1,
                "the worker to call the store");

            var stopwatch = Stopwatch.StartNew();
            var exception = Record.Exception(sink.Dispose);
            stopwatch.Stop();

            Assert.Null(exception);
            Assert.True(
                stopwatch.Elapsed < WAIT_TIMEOUT,
                "Dispose must return after the shutdown timeout even if the store hangs.");
        }
        finally
        {
            gate.TrySetResult();
        }

        await WaitForAsync(
            () => store.Objects.Length == 1,
            "the hung upload to finish after the gate is released");
    }

    private static S3LogSink CreateSink(
        FakeS3LogObjectStore store,
        S3LoggingSettings settings,
        TimeSpan flushInterval,
        TimeSpan? shutdownTimeout = null) =>
        new(
            settings,
            store,
            flushInterval: flushInterval,
            retryDelay: TimeSpan.FromMilliseconds(5),
            shutdownTimeout: shutdownTimeout ?? WAIT_TIMEOUT);

    private static Logger CreateLogger(S3LogSink sink) =>
        new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .WriteTo.Sink(sink)
            .CreateLogger();

    private static S3LoggingSettings CreateSettings(
        int maxBatchBytes = 1024 * 1024,
        int maxQueueSize = 100,
        int maxAttempts = 3) =>
        new()
        {
            Enabled = true,
            ServiceUrl = "http://minio:9000",
            Bucket = "barbersearch-logs",
            Region = "us-east-1",
            AccessKey = "test-access-key",
            SecretKey = "test-secret-key",
            ForcePathStyle = true,
            Prefix = S3LoggingSettings.DEFAULT_PREFIX,
            FlushIntervalSeconds = 30,
            MaxBatchBytes = maxBatchBytes,
            MaxQueueSize = maxQueueSize,
            MaxAttempts = maxAttempts,
            RetryDelayMilliseconds = 1000,
            ShutdownFlushTimeoutSeconds = 10
        };

    private static async Task WaitForAsync(Func<bool> condition, string description)
    {
        var stopwatch = Stopwatch.StartNew();

        while (!condition())
        {
            if (stopwatch.Elapsed > WAIT_TIMEOUT)
            {
                Assert.Fail(
                    $"Timed out after {WAIT_TIMEOUT.TotalSeconds:0} seconds waiting for {description}.");
            }

            await Task.Delay(10);
        }
    }

    private static void AssertObjectKey(string key)
    {
        Assert.Matches(
            @"^logs/backend/\d{4}/\d{2}/\d{2}/\d{8}T\d{9}Z-[0-9a-f]{32}\.ndjson\.gz$",
            key);

        var fileName = key[(key.LastIndexOf('/') + 1)..];
        var timestamp = DateTimeOffset.ParseExact(
            fileName[..19],
            "yyyyMMdd'T'HHmmssfff'Z'",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

        Assert.EndsWith(
            timestamp.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture),
            key[..key.LastIndexOf('/')],
            StringComparison.Ordinal);
        Assert.True(
            (DateTimeOffset.UtcNow - timestamp).Duration() < TimeSpan.FromMinutes(1),
            "The object key timestamp must be in UTC.");
    }

    private static byte[] Decompress(byte[] compressed)
    {
        using var input = new MemoryStream(compressed, writable: false);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();

        gzip.CopyTo(output);

        return output.ToArray();
    }

    private static string[] ReadNdjsonLines(byte[] payload)
    {
        Assert.NotEmpty(payload);
        Assert.False(
            payload.Length >= 3 && payload[0] == 0xEF && payload[1] == 0xBB && payload[2] == 0xBF,
            "The NDJSON payload must not start with a UTF-8 BOM.");
        Assert.Equal((byte)'{', payload[0]);

        var text = Encoding.UTF8.GetString(payload);

        Assert.EndsWith("\n", text, StringComparison.Ordinal);

        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        foreach (var line in lines)
        {
            using var document = JsonDocument.Parse(line);

            Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
        }

        return lines;
    }

    private static int CountLines(byte[] compressed) =>
        Encoding.UTF8
            .GetString(Decompress(compressed))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Length;

    /// <summary>
    /// Хранилище в памяти: записывает попытки и успешные объекты, умеет падать и «зависать».
    /// </summary>
    private sealed class FakeS3LogObjectStore : IS3LogObjectStore
    {
        private readonly object _sync = new();
        private readonly List<string> _attemptKeys = [];
        private readonly List<UploadedObject> _objects = [];
        private int _failuresRemaining;
        private Task? _gate;

        public FakeS3LogObjectStore(int failuresRemaining = 0)
        {
            _failuresRemaining = failuresRemaining;
        }

        public int AttemptCount
        {
            get
            {
                lock (_sync)
                {
                    return _attemptKeys.Count;
                }
            }
        }

        public string[] AttemptKeys
        {
            get
            {
                lock (_sync)
                {
                    return _attemptKeys.ToArray();
                }
            }
        }

        public UploadedObject[] Objects
        {
            get
            {
                lock (_sync)
                {
                    return _objects.ToArray();
                }
            }
        }

        public void BlockPuts(Task gate)
        {
            lock (_sync)
            {
                _gate = gate;
            }
        }

        public async Task PutAsync(string key, Stream content, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();

            content.CopyTo(buffer);

            Task? gate;

            lock (_sync)
            {
                _attemptKeys.Add(key);
                gate = _gate;
            }

            if (gate is not null)
            {
                await gate;
            }

            var fail = false;

            lock (_sync)
            {
                if (_failuresRemaining > 0)
                {
                    _failuresRemaining--;
                    fail = true;
                }
                else
                {
                    _objects.Add(new UploadedObject(key, buffer.ToArray()));
                }
            }

            if (fail)
            {
                throw new IOException("The fake log store rejected the upload.");
            }
        }

        public sealed record UploadedObject(string Key, byte[] Content);
    }
}
