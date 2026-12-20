using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Threading.Channels;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace BarberSearch.Web.Deployment;

/// <summary>
/// Sink Serilog, отправляющий журнал в S3 батчами NDJSON, сжатыми gzip.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Emit"/> только форматирует событие в одну JSON-строку через
/// <see cref="CompactJsonFormatter"/> и кладёт байты в ограниченную очередь; сетевых вызовов
/// в потоке логирования нет. Фоновый воркер копит батч до <see cref="S3LoggingSettings.MaxBatchBytes"/>
/// или <see cref="S3LoggingSettings.FlushIntervalSeconds"/>, сжимает его gzip и загружает в
/// объектное хранилище.
/// </para>
/// <para>
/// Ключ объекта: <c>{prefix}/{yyyy}/{MM}/{dd}/{yyyyMMddTHHmmssfffZ}-{guid:N}.ndjson.gz</c> в UTC.
/// Каждый батч — отдельный объект, поэтому ретенцию задаёт S3 lifecycle по префиксу.
/// </para>
/// <para>
/// Очередь переполняется без блокировки: новые события отбрасываются, счётчик
/// <see cref="DroppedEvents"/> растёт. Ошибка загрузки повторяется до
/// <see cref="S3LoggingSettings.MaxAttempts"/> раз с экспоненциальной задержкой, ограниченной
/// сверху <see cref="MAX_RETRY_DELAY"/>; после этого батч отбрасывается, а воркер продолжает
/// работу. Внутри sink нельзя логировать через Serilog (рекурсия) — диагностика идёт в
/// <see cref="SelfLog"/>.
/// </para>
/// <para>
/// <see cref="Dispose"/> завершает очередь, ждёт отправки остатка не дольше
/// <see cref="S3LoggingSettings.ShutdownFlushTimeoutSeconds"/>, затем отменяет воркер и
/// освобождает хранилище. Исключений Dispose не бросает.
/// </para>
/// </remarks>
internal sealed class S3LogSink : ILogEventSink, IDisposable
{
    private static readonly CompositeFormat OBJECT_KEY_FORMAT = CompositeFormat.Parse(
        "{0}/{1:yyyy}/{1:MM}/{1:dd}/{1:yyyyMMdd'T'HHmmssfff'Z'}-{2:N}.ndjson.gz");

    /// <summary>
    /// Сколько ждать выхода воркера после отмены, прежде чем освободить хранилище.
    /// </summary>
    private static readonly TimeSpan WORKER_CANCEL_GRACE = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Верхний предел экспоненциальной задержки перед повтором загрузки батча (60 секунд):
    /// не даёт воркеру простаивать часами при большой <see cref="S3LoggingSettings.RetryDelayMilliseconds"/>
    /// и <see cref="S3LoggingSettings.MaxAttempts"/>.
    /// </summary>
    private static readonly TimeSpan MAX_RETRY_DELAY = TimeSpan.FromMilliseconds(60_000);

    private readonly IS3LogObjectStore _store;
    private readonly CompactJsonFormatter _formatter = new();
    private readonly Channel<byte[]> _channel;
    private readonly string _prefix;
    private readonly int _maxBatchBytes;
    private readonly int _maxQueueSize;
    private readonly int _maxAttempts;
    private readonly TimeSpan _flushInterval;
    private readonly TimeSpan _retryDelay;
    private readonly TimeSpan _shutdownTimeout;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _workerTask;

    private long _droppedEvents;
    private long _failedBatches;
    private int _disposed;

    /// <summary>
    /// Создаёт sink по настройкам <c>Logging:S3</c>.
    /// </summary>
    /// <param name="settings">Проверенные настройки S3.</param>
    /// <param name="store">Транспорт загрузки объектов.</param>
    public S3LogSink(S3LoggingSettings settings, IS3LogObjectStore store)
        : this(settings, store, flushInterval: null, retryDelay: null)
    {
    }

    /// <summary>
    /// Создаёт sink с переопределёнными интервалами — для тестов без реальных пауз.
    /// </summary>
    /// <param name="settings">Проверенные настройки S3.</param>
    /// <param name="store">Транспорт загрузки объектов.</param>
    /// <param name="flushInterval">Интервал отправки неполного батча; <c>null</c> — из настроек.</param>
    /// <param name="retryDelay">Базовая задержка повтора; <c>null</c> — из настроек.</param>
    /// <param name="shutdownTimeout">Таймаут остановки; <c>null</c> — из настроек.</param>
    internal S3LogSink(
        S3LoggingSettings settings,
        IS3LogObjectStore store,
        TimeSpan? flushInterval,
        TimeSpan? retryDelay,
        TimeSpan? shutdownTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(store);

        _store = store;
        _prefix = NormalizePrefix(settings.Prefix);
        _maxBatchBytes = settings.MaxBatchBytes;
        _maxQueueSize = settings.MaxQueueSize;
        _maxAttempts = settings.MaxAttempts;
        _flushInterval = flushInterval ?? TimeSpan.FromSeconds(settings.FlushIntervalSeconds);
        _retryDelay = retryDelay ?? TimeSpan.FromMilliseconds(settings.RetryDelayMilliseconds);
        _shutdownTimeout = shutdownTimeout ?? TimeSpan.FromSeconds(settings.ShutdownFlushTimeoutSeconds);

        // Wait + TryWrite: запись никогда не блокирует поток логирования, а false означает
        // переполнение и позволяет посчитать отброшенные события. DropWrite вернул бы true и
        // скрыл бы потерю.
        _channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(settings.MaxQueueSize)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });

        _workerTask = Task.Run(() => RunAsync(_cts.Token));
    }

    /// <summary>
    /// Количество событий, отброшенных из-за переполнения очереди.
    /// </summary>
    internal long DroppedEvents => Interlocked.Read(ref _droppedEvents);

    /// <summary>
    /// Количество батчей, потерянных после исчерпания попыток загрузки.
    /// </summary>
    internal long FailedBatches => Interlocked.Read(ref _failedBatches);

    /// <inheritdoc />
    public void Emit(LogEvent logEvent)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            using var writer = new StringWriter(CultureInfo.InvariantCulture);

            _formatter.Format(logEvent, writer);

            // CompactJsonFormatter сам завершает событие переводом строки (на Windows — \r\n).
            // Снимаем его и добавляем ровно один '\n': каждое событие — одна строка NDJSON
            // на любой ОС, без пустых строк между записями.
            var json = writer.ToString().TrimEnd('\r', '\n');

            // UTF-8 без BOM: Encoding.UTF8.GetBytes не пишет префикс.
            var line = Encoding.UTF8.GetBytes(json + "\n");

            if (!_channel.Writer.TryWrite(line))
            {
                var dropped = Interlocked.Increment(ref _droppedEvents);

                if (dropped == 1)
                {
                    WriteDiagnostic(
                        "S3 log sink queue is full (max {0} events); further events are dropped "
                        + "until the queue drains.",
                        _maxQueueSize);
                }
            }
        }
        catch (Exception exception)
        {
            // Emit не имеет права бросать: исключение из sink уронило бы обработку запроса.
            WriteDiagnostic(
                "S3 log sink failed to format a log event: {0}.",
                exception.GetType().Name);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            // Завершаем запись: воркер дочитает очередь и отправит остаток.
            _channel.Writer.TryComplete();
        }
        catch (Exception exception)
        {
            WriteDiagnostic(
                "S3 log sink failed to complete the queue: {0}.",
                exception.GetType().Name);
        }

        try
        {
            if (!_workerTask.Wait(_shutdownTimeout))
            {
                _cts.Cancel();

                // Даём воркеру увидеть отмену, чтобы он не обращался к хранилищу после
                // освобождения. Если он всё ещё в сетевом вызове, ждём не дольше таймаута
                // остановки: корректность shutdown важнее доставки хвоста журнала.
                _workerTask.Wait(WORKER_CANCEL_GRACE);
            }
        }
        catch (Exception exception)
        {
            WriteDiagnostic(
                "S3 log sink worker did not stop cleanly: {0}.",
                exception.GetType().Name);
        }

        try
        {
            _cts.Dispose();
        }
        catch (Exception exception)
        {
            WriteDiagnostic(
                "S3 log sink failed to dispose its cancellation source: {0}.",
                exception.GetType().Name);
        }

        if (_store is IDisposable disposable)
        {
            try
            {
                disposable.Dispose();
            }
            catch (Exception exception)
            {
                WriteDiagnostic(
                    "S3 log sink failed to dispose the object store: {0}.",
                    exception.GetType().Name);
            }
        }
    }

    private static void WriteDiagnostic(string message, params object?[] args)
    {
        try
        {
            SelfLog.WriteLine(message, args);
        }
        catch (Exception)
        {
            // Диагностика не должна ронять приложение; другого канала у sink нет.
        }
    }

    private static string NormalizePrefix(string? prefix)
    {
        var normalized = prefix?.Trim().Trim('/') ?? string.Empty;

        return string.IsNullOrEmpty(normalized) ? S3LoggingSettings.DEFAULT_PREFIX : normalized;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var batch = new List<byte[]>();
        var batchBytes = 0;
        var flushDeadline = DateTimeOffset.UtcNow + _flushInterval;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                while (!cancellationToken.IsCancellationRequested
                    && _channel.Reader.TryRead(out var line))
                {
                    if (batchBytes > 0 && batchBytes + line.Length > _maxBatchBytes)
                    {
                        await UploadAsync(batch, cancellationToken);
                        batch.Clear();
                        batchBytes = 0;
                    }

                    if (batch.Count == 0)
                    {
                        // Интервал считается от первого события батча, а не от простоя воркера.
                        flushDeadline = DateTimeOffset.UtcNow + _flushInterval;
                    }

                    batch.Add(line);
                    batchBytes += line.Length;

                    if (batchBytes >= _maxBatchBytes)
                    {
                        await UploadAsync(batch, cancellationToken);
                        batch.Clear();
                        batchBytes = 0;
                        flushDeadline = DateTimeOffset.UtcNow + _flushInterval;
                    }
                }

                if (batch.Count > 0 && DateTimeOffset.UtcNow >= flushDeadline)
                {
                    await UploadAsync(batch, cancellationToken);
                    batch.Clear();
                    batchBytes = 0;
                    flushDeadline = DateTimeOffset.UtcNow + _flushInterval;
                    continue;
                }

                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

                if (batch.Count > 0)
                {
                    var remaining = flushDeadline - DateTimeOffset.UtcNow;

                    if (remaining > TimeSpan.Zero)
                    {
                        waitCts.CancelAfter(remaining);
                    }
                }

                bool hasData;

                try
                {
                    hasData = await _channel.Reader.WaitToReadAsync(waitCts.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Истёк интервал flush: следующий проход отправит накопленный батч.
                    continue;
                }

                if (!hasData)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Отмена после таймаута в Dispose: остаток не отправляем.
            return;
        }
        catch (Exception exception)
        {
            WriteDiagnostic(
                "S3 log sink worker failed: {0}.",
                exception.GetType().Name);
            return;
        }

        if (batch.Count > 0 && !cancellationToken.IsCancellationRequested)
        {
            await UploadAsync(batch, cancellationToken);
        }
    }

    private async Task UploadAsync(List<byte[]> batch, CancellationToken cancellationToken)
    {
        if (batch.Count == 0 || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var payload = Compress(batch);
        var key = BuildKey(DateTimeOffset.UtcNow);

        for (var attempt = 1; attempt <= _maxAttempts; attempt++)
        {
            try
            {
                using var stream = new MemoryStream(payload, writable: false);

                await _store.PutAsync(key, stream, cancellationToken);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                if (attempt >= _maxAttempts)
                {
                    Interlocked.Increment(ref _failedBatches);
                    WriteDiagnostic(
                        "S3 log batch upload failed after {0} attempts ({1}); the batch of {2} "
                        + "compressed bytes is dropped.",
                        attempt,
                        exception.GetType().Name,
                        payload.Length);
                    return;
                }

                WriteDiagnostic(
                    "S3 log batch upload attempt {0} of {1} failed ({2}); retrying.",
                    attempt,
                    _maxAttempts,
                    exception.GetType().Name);

                try
                {
                    await Task.Delay(GetRetryDelay(attempt), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Задержка перед повтором после неудачной попытки:
    /// <c>min(RetryDelayMilliseconds * 2^(attempt-1), MAX_RETRY_DELAY)</c>.
    /// </summary>
    private TimeSpan GetRetryDelay(int attempt)
    {
        // Экспоненциальная задержка: RetryDelay, 2×RetryDelay, 4×RetryDelay, ... с потолком
        // MAX_RETRY_DELAY (60 с), чтобы воркер не зависал на батче при больших настройках.
        var factor = 1L << (attempt - 1);
        var delay = TimeSpan.FromTicks(_retryDelay.Ticks * factor);

        return delay < MAX_RETRY_DELAY ? delay : MAX_RETRY_DELAY;
    }

    private string BuildKey(DateTimeOffset timestamp)
    {
        var utc = timestamp.ToUniversalTime();

        // Инвариантная культура: ключ не должен зависеть от локали процесса.
        return string.Format(
            CultureInfo.InvariantCulture,
            OBJECT_KEY_FORMAT,
            _prefix,
            utc,
            Guid.NewGuid());
    }

    private static byte[] Compress(List<byte[]> batch)
    {
        using var buffer = new MemoryStream();

        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            foreach (var line in batch)
            {
                gzip.Write(line, 0, line.Length);
            }
        }

        return buffer.ToArray();
    }
}
