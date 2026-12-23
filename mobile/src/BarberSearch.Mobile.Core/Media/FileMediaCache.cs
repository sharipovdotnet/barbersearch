using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Media;

/// <summary>
/// Файловый LRU-кэш публичных изображений с проверкой содержимого.
/// </summary>
/// <remarks>
/// <para>
/// Файлы лежат в приватной кэш-папке приложения под именами <c>{sha256(url)}.{ext}</c>, а
/// <c>index.json</c> хранит только хеш, имя файла, размер и время — без URL. Запись индекса
/// и файлов идёт под семафором через временный файл и атомарное переименование.
/// </para>
/// <para>
/// Кэшируются только ответы <c>200</c> с <c>Content-Type: image/*</c> и сигнатурой
/// JPEG/PNG/WebP/GIF. <c>Cache-Control: no-store</c> не кэшируется; <c>must-revalidate</c> и
/// <c>max-age=0</c> намеренно сохраняются ради офлайн-просмотра. Повторы запроса не
/// выполняются, а один и тот же URL в параллельных вызовах скачивается один раз.
/// </para>
/// <para>
/// Журнал получает только исход, размер и длительность: URL, имена файлов и содержимое в
/// него не попадают. Медиа на диске не шифруется — это публичные изображения.
/// </para>
/// </remarks>
public sealed class FileMediaCache : IMediaCache, IDisposable
{
    private const string IndexFileName = "index.json";

    private static readonly JsonSerializerOptions IndexJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly TimeProvider _timeProvider;
    private readonly string _root;
    private readonly HttpClient _httpClient;
    private readonly IConnectivity? _connectivity;
    private readonly IOfflineDiagnostics? _diagnostics;
    private readonly MediaCacheOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _prefetchGate = new(2, 2);
    private readonly ConcurrentDictionary<string, Task<FetchResult>> _inFlight =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, IndexEntry> _entries = new(StringComparer.Ordinal);

    private bool _indexLoaded;
    private long _generation;
    private long _hits;
    private long _misses;
    private long _evictions;

    /// <summary>
    /// Создаёт файловый кэш.
    /// </summary>
    /// <param name="timeProvider">Часы для TTL и LRU.</param>
    /// <param name="rootDirectory">Корень кэша: <c>CacheDirectory/media-cache</c>.</param>
    /// <param name="httpClient">Отдельный клиент без авторизации и cookies.</param>
    /// <param name="connectivity">Подсказка о сети; без неё попытка сети считается разрешённой.</param>
    /// <param name="diagnostics">Обезличенный приёмник; может отсутствовать.</param>
    /// <param name="options">Лимиты и TTL; <c>null</c> — значения по умолчанию.</param>
    /// <exception cref="ArgumentException">Корень кэша пуст.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Лимиты или TTL некорректны.</exception>
    public FileMediaCache(
        TimeProvider timeProvider,
        string rootDirectory,
        HttpClient httpClient,
        IConnectivity? connectivity = null,
        IOfflineDiagnostics? diagnostics = null,
        MediaCacheOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        ArgumentNullException.ThrowIfNull(httpClient);

        _options = options ?? new MediaCacheOptions();

        if (_options.MaxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), _options.MaxBytes, "Лимит кэша должен быть положительным.");
        }

        if (_options.MaxEntries <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), _options.MaxEntries, "Число записей кэша должно быть положительным.");
        }

        if (_options.MaxEntryBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), _options.MaxEntryBytes, "Лимит одного файла должен быть положительным.");
        }

        if (_options.MaxAge < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), _options.MaxAge, "Срок жизни кэша не может быть отрицательным.");
        }

        _timeProvider = timeProvider;
        _root = rootDirectory;
        _httpClient = httpClient;
        _connectivity = connectivity;
        _diagnostics = diagnostics;
    }

    /// <inheritdoc />
    public async Task<MediaCacheEntry?> GetAsync(string url, CancellationToken ct = default)
    {
        var normalized = NormalizeUrl(url);
        var keyHash = HashUrl(normalized);
        var started = _timeProvider.GetTimestamp();

        var cached = await TryGetCachedAsync(normalized, keyHash, touch: true, ct)
            .ConfigureAwait(false);

        if (cached is not null)
        {
            Interlocked.Increment(ref _hits);
            RecordCache("hit", cached.Bytes, ElapsedMs(started));

            return cached;
        }

        Interlocked.Increment(ref _misses);

        FetchResult result;

        try
        {
            result = await GetOrStartFetchAsync(normalized, keyHash)
                .WaitAsync(ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            RecordCache("miss", null, ElapsedMs(started));

            return null;
        }

        RecordCache(result.Outcome, result.Entry?.Bytes, ElapsedMs(started));

        return result.Entry;
    }

    /// <inheritdoc />
    public async Task PrefetchAsync(IReadOnlyList<string> urls, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(urls);
        ct.ThrowIfCancellationRequested();

        var unique = new List<string>(urls.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var url in urls)
        {
            var normalized = NormalizeUrl(url);

            if (seen.Add(normalized))
            {
                unique.Add(normalized);
            }
        }

        if (unique.Count == 0)
        {
            return;
        }

        var tasks = new List<Task>(unique.Count);

        foreach (var url in unique)
        {
            tasks.Add(PrefetchOneAsync(url, ct));
        }

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Предзагрузка — подсказка: её сбой не должен влиять на экран.
        }
    }

    /// <inheritdoc />
    public async Task InvalidateAsync(string url, CancellationToken ct = default)
    {
        var normalized = NormalizeUrl(url);
        var keyHash = HashUrl(normalized);
        ct.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);

            try
            {
                await EnsureIndexLoadedAsync(ct).ConfigureAwait(false);

                if (_entries.Remove(keyHash, out var entry))
                {
                    TryDelete(Path.Combine(_root, entry.FileName));
                    await PersistIndexAsync(ct).ConfigureAwait(false);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Инвалидация best-effort: следующий онлайн-запрос всё равно обновит файл.
        }
    }

    /// <inheritdoc />
    public async Task<MediaCacheStats> GetStatsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);

            try
            {
                await EnsureIndexLoadedAsync(ct).ConfigureAwait(false);

                long bytes = 0;

                foreach (var entry in _entries.Values)
                {
                    bytes += entry.Bytes;
                }

                return new MediaCacheStats(
                    _entries.Count,
                    bytes,
                    _options.MaxBytes,
                    Interlocked.Read(ref _hits),
                    Interlocked.Read(ref _misses),
                    Interlocked.Read(ref _evictions));
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return new MediaCacheStats(
                0,
                0,
                _options.MaxBytes,
                Interlocked.Read(ref _hits),
                Interlocked.Read(ref _misses),
                Interlocked.Read(ref _evictions));
        }
    }

    /// <inheritdoc />
    public async Task ClearAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _generation);

        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);

            try
            {
                _entries.Clear();
                _indexLoaded = true;

                if (Directory.Exists(_root))
                {
                    foreach (var file in Directory.EnumerateFiles(_root))
                    {
                        TryDelete(file);
                    }
                }
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Очистка при выходе не должна мешать выходу; файлы удалятся при следующей попытке.
        }
    }

    /// <summary>
    /// Освобождает семафоры кэша.
    /// </summary>
    public void Dispose()
    {
        _gate.Dispose();
        _prefetchGate.Dispose();
    }

    /// <summary>
    /// Предзагружает один адрес, соблюдая общий лимит параллельности.
    /// </summary>
    private async Task PrefetchOneAsync(string url, CancellationToken ct)
    {
        try
        {
            var keyHash = HashUrl(url);
            var cached = await TryGetCachedAsync(url, keyHash, touch: false, ct).ConfigureAwait(false);

            if (cached is not null)
            {
                return;
            }

            await _prefetchGate.WaitAsync(ct).ConfigureAwait(false);

            try
            {
                await GetOrStartFetchAsync(url, keyHash).WaitAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _prefetchGate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Один неудачный кадр не должен отменять остальную предзагрузку.
        }
    }

    /// <summary>
    /// Читает сохранённый файл, проверяя срок и содержимое.
    /// </summary>
    private async Task<MediaCacheEntry?> TryGetCachedAsync(
        string url,
        string keyHash,
        bool touch,
        CancellationToken ct)
    {
        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);

            try
            {
                await EnsureIndexLoadedAsync(ct).ConfigureAwait(false);

                if (!_entries.TryGetValue(keyHash, out var entry))
                {
                    return null;
                }

                var path = Path.Combine(_root, entry.FileName);
                var now = _timeProvider.GetUtcNow();
                var expired = now - entry.StoredAt >= _options.MaxAge;

                if (expired || !await IsFileValidAsync(path, entry, ct).ConfigureAwait(false))
                {
                    _entries.Remove(keyHash);
                    TryDelete(path);
                    await PersistIndexAsync(ct).ConfigureAwait(false);

                    return null;
                }

                if (touch)
                {
                    entry.LastUsedAt = now;
                    await PersistIndexAsync(ct).ConfigureAwait(false);
                }

                return new MediaCacheEntry(path, url, entry.Bytes, entry.StoredAt, entry.LastUsedAt);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Возвращает уже идущую загрузку адреса или запускает новую, не давая дублей.
    /// </summary>
    private Task<FetchResult> GetOrStartFetchAsync(string url, string keyHash)
    {
        while (true)
        {
            if (_inFlight.TryGetValue(keyHash, out var existing))
            {
                return existing;
            }

            var generation = Interlocked.Read(ref _generation);
            var task = FetchSafeAsync(url, keyHash, generation);

            if (_inFlight.TryAdd(keyHash, task))
            {
                _ = task.ContinueWith(
                    _ => _inFlight.TryRemove(
                        new KeyValuePair<string, Task<FetchResult>>(keyHash, task)),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                return task;
            }
        }
    }

    /// <summary>
    /// Скачивает адрес и превращает любой сбой в промах, кроме отмены.
    /// </summary>
    private async Task<FetchResult> FetchSafeAsync(string url, string keyHash, long generation)
    {
        try
        {
            return await DownloadAndStoreAsync(url, keyHash, generation).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return new FetchResult(null, "miss");
        }
    }

    /// <summary>
    /// Выполняет GET без авторизации, проверяет тип и сигнатуру и сохраняет файл.
    /// </summary>
    private async Task<FetchResult> DownloadAndStoreAsync(string url, string keyHash, long generation)
    {
        if (_connectivity is { IsOnline: false })
        {
            return new FetchResult(null, "miss");
        }

        var temporaryPath = Path.Combine(_root, $".{keyHash}.{Guid.NewGuid():N}.tmp");

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url, UriKind.Absolute));
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None)
                .ConfigureAwait(false);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                return new FetchResult(null, "miss");
            }

            if (HasNoStore(response))
            {
                return new FetchResult(null, "not-cacheable");
            }

            var extension = ExtensionFromContentType(response.Content.Headers.ContentType?.MediaType);

            if (extension is null)
            {
                return new FetchResult(null, "not-cacheable");
            }

            if (response.Content.Headers.ContentLength is { } length && length > _options.MaxEntryBytes)
            {
                return new FetchResult(null, "too-large");
            }

            Directory.CreateDirectory(_root);

            long total = 0;
            var header = new byte[12];
            var headerLength = 0;
            var tooLarge = false;
            var downloadFailed = false;

            await using (var source = await response.Content
                .ReadAsStreamAsync(CancellationToken.None)
                .ConfigureAwait(false))
            await using (var target = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true))
            {
                var buffer = ArrayPool<byte>.Shared.Rent(81920);

                try
                {
                    while (true)
                    {
                        var remaining = _options.MaxEntryBytes - total;
                        var maxRead = remaining >= buffer.Length
                            ? buffer.Length
                            : (int)remaining + 1;
                        var read = await source
                            .ReadAsync(buffer.AsMemory(0, maxRead), CancellationToken.None)
                            .ConfigureAwait(false);

                        if (read == 0)
                        {
                            break;
                        }

                        total += read;

                        if (total > _options.MaxEntryBytes)
                        {
                            tooLarge = true;
                            break;
                        }

                        if (headerLength < header.Length)
                        {
                            var copy = Math.Min(read, header.Length - headerLength);
                            Array.Copy(buffer, 0, header, headerLength, copy);
                            headerLength += copy;
                        }

                        try
                        {
                            await target
                                .WriteAsync(buffer.AsMemory(0, read), CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                        catch (IOException)
                        {
                            downloadFailed = true;
                            break;
                        }
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            if (tooLarge)
            {
                TryDelete(temporaryPath);

                return new FetchResult(null, "too-large");
            }

            if (downloadFailed)
            {
                TryDelete(temporaryPath);

                return new FetchResult(null, "miss");
            }

            var detected = DetectImageExtension(header.AsSpan(0, headerLength));

            if (detected is null || !string.Equals(detected, extension, StringComparison.Ordinal))
            {
                TryDelete(temporaryPath);

                return new FetchResult(null, "not-cacheable");
            }

            return await StoreDownloadedAsync(url, keyHash, temporaryPath, extension, total, generation)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            TryDelete(temporaryPath);

            return new FetchResult(null, "miss");
        }
    }

    /// <summary>
    /// Переносит скачанный файл в кэш, обновляет индекс и применяет LRU.
    /// </summary>
    private async Task<FetchResult> StoreDownloadedAsync(
        string url,
        string keyHash,
        string temporaryPath,
        string extension,
        long bytes,
        long generation)
    {
        var evicted = new Eviction(0, 0);
        FetchResult result;

        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);

        try
        {
            await EnsureIndexLoadedAsync(CancellationToken.None).ConfigureAwait(false);

            if (Interlocked.Read(ref _generation) != generation)
            {
                TryDelete(temporaryPath);

                return new FetchResult(null, "miss");
            }

            var fileName = string.Concat(keyHash, ".", extension);
            var finalPath = Path.Combine(_root, fileName);

            Directory.CreateDirectory(_root);

            if (_entries.TryGetValue(keyHash, out var previous)
                && !string.Equals(previous.FileName, fileName, StringComparison.Ordinal))
            {
                TryDelete(Path.Combine(_root, previous.FileName));
            }

            File.Move(temporaryPath, finalPath, overwrite: true);

            var now = _timeProvider.GetUtcNow();

            _entries[keyHash] = new IndexEntry
            {
                KeyHash = keyHash,
                FileName = fileName,
                Bytes = bytes,
                StoredAt = now,
                LastUsedAt = now,
            };

            evicted = EvictLocked(keyHash);
            result = new FetchResult(new MediaCacheEntry(finalPath, url, bytes, now, now), "miss");

            await PersistIndexAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        if (evicted.Count > 0)
        {
            Interlocked.Add(ref _evictions, evicted.Count);
            RecordEviction(evicted);
        }

        return result;
    }

    /// <summary>
    /// Вытесняет самые старые записи, не трогая только что добавленную.
    /// </summary>
    private Eviction EvictLocked(string justAddedKeyHash)
    {
        var count = 0;
        long bytes = 0;
        var totalBytes = _entries.Values.Sum(entry => entry.Bytes);

        while (_entries.Count > _options.MaxEntries || totalBytes > _options.MaxBytes)
        {
            IndexEntry? oldest = null;

            foreach (var entry in _entries.Values)
            {
                if (string.Equals(entry.KeyHash, justAddedKeyHash, StringComparison.Ordinal))
                {
                    continue;
                }

                if (oldest is null || entry.LastUsedAt < oldest.LastUsedAt)
                {
                    oldest = entry;
                }
            }

            if (oldest is null)
            {
                break;
            }

            _entries.Remove(oldest.KeyHash);
            TryDelete(Path.Combine(_root, oldest.FileName));
            totalBytes -= oldest.Bytes;
            bytes += oldest.Bytes;
            count++;
        }

        return new Eviction(count, bytes);
    }

    /// <summary>
    /// Загружает индекс один раз; отсутствие или порча индекса дают чистый старт.
    /// </summary>
    private async Task EnsureIndexLoadedAsync(CancellationToken ct)
    {
        if (_indexLoaded)
        {
            return;
        }

        Directory.CreateDirectory(_root);

        var indexPath = Path.Combine(_root, IndexFileName);

        if (!File.Exists(indexPath))
        {
            _entries.Clear();
            _indexLoaded = true;
            DeleteOrphans([]);

            return;
        }

        try
        {
            var json = await File.ReadAllTextAsync(indexPath, ct).ConfigureAwait(false);
            var document = JsonSerializer.Deserialize<IndexDocument>(json, IndexJsonOptions);

            if (document?.Entries is null)
            {
                throw new JsonException("Индекс медиа-кэша не содержит списка записей.");
            }

            var loaded = new Dictionary<string, IndexEntry>(StringComparer.Ordinal);
            var now = _timeProvider.GetUtcNow();
            var changed = false;

            foreach (var entry in document.Entries)
            {
                if (!IsValidEntry(entry) || !loaded.TryAdd(entry.KeyHash, entry))
                {
                    throw new JsonException("Запись индекса медиа-кэша некорректна.");
                }

                var path = Path.Combine(_root, entry.FileName);
                var expired = now - entry.StoredAt >= _options.MaxAge;

                if (expired || !await IsFileValidAsync(path, entry, ct).ConfigureAwait(false))
                {
                    loaded.Remove(entry.KeyHash);
                    TryDelete(path);
                    changed = true;
                }
            }

            _entries.Clear();

            foreach (var entry in loaded.Values)
            {
                _entries[entry.KeyHash] = entry;
            }

            _indexLoaded = true;
            DeleteOrphans(loaded.Values.Select(entry => entry.FileName));

            if (changed)
            {
                await PersistIndexAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Повреждённый индекс хуже утечки: удаляем осиротевшие файлы и начинаем с нуля.
            _entries.Clear();
            _indexLoaded = true;
            DeleteOrphans([]);
            await PersistIndexAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Записывает индекс через временный файл и атомарное переименование.
    /// </summary>
    private async Task PersistIndexAsync(CancellationToken ct)
    {
        var indexPath = Path.Combine(_root, IndexFileName);
        var temporaryPath = Path.Combine(_root, $".index-{Guid.NewGuid():N}.tmp");

        try
        {
            Directory.CreateDirectory(_root);

            var document = new IndexDocument
            {
                Entries = _entries.Values
                    .OrderBy(entry => entry.KeyHash, StringComparer.Ordinal)
                    .ToList(),
            };

            var json = JsonSerializer.Serialize(document, IndexJsonOptions);
            await File.WriteAllTextAsync(temporaryPath, json, ct).ConfigureAwait(false);
            File.Move(temporaryPath, indexPath, overwrite: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDelete(temporaryPath);

            throw;
        }
        catch (Exception)
        {
            // Индекс — производная структура: сбой записи не должен ломать чтение файла.
            TryDelete(temporaryPath);
        }
    }

    /// <summary>
    /// Удаляет файлы, не перечисленные в индексе.
    /// </summary>
    private void DeleteOrphans(IEnumerable<string> keep)
    {
        try
        {
            if (!Directory.Exists(_root))
            {
                return;
            }

            var names = new HashSet<string>(keep, StringComparer.Ordinal);

            foreach (var file in Directory.EnumerateFiles(_root))
            {
                var name = Path.GetFileName(file);

                if (string.Equals(name, IndexFileName, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!names.Contains(name))
                {
                    TryDelete(file);
                }
            }
        }
        catch (Exception)
        {
            // Уборка осиротевших файлов — best-effort и не должна ломать чтение.
        }
    }

    /// <summary>
    /// Проверяет, что файл совпадает с записью индекса и имеет ожидаемую сигнатуру.
    /// </summary>
    private async Task<bool> IsFileValidAsync(string path, IndexEntry entry, CancellationToken ct)
    {
        try
        {
            var info = new FileInfo(path);

            if (!info.Exists
                || info.Length != entry.Bytes
                || info.Length <= 0
                || info.Length > _options.MaxEntryBytes)
            {
                return false;
            }

            var extension = ExtensionOf(entry.FileName);

            if (extension is null)
            {
                return false;
            }

            var header = new byte[12];

            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                useAsync: true);
            var read = await stream.ReadAsync(header.AsMemory(), ct).ConfigureAwait(false);

            return string.Equals(
                DetectImageExtension(header.AsSpan(0, read)),
                extension,
                StringComparison.Ordinal);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Проверяет запись индекса: хеш, имя файла и размер в допустимых пределах.
    /// </summary>
    private bool IsValidEntry(IndexEntry entry)
    {
        if (!IsHash(entry.KeyHash)
            || entry.Bytes <= 0
            || entry.Bytes > _options.MaxEntryBytes)
        {
            return false;
        }

        var prefix = entry.KeyHash + ".";

        if (!entry.FileName.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var extension = entry.FileName[prefix.Length..];

        return extension is "jpg" or "png" or "webp" or "gif";
    }

    /// <summary>
    /// Записывает обезличенное событие чтения/загрузки.
    /// </summary>
    private void RecordCache(string outcome, long? bytes, long? durationMs)
    {
        if (_diagnostics is null)
        {
            return;
        }

        try
        {
            _diagnostics.Record(new OfflineDiagnostic(
                OfflineDiagnosticArea.Media,
                "Media.Cache",
                Outcome: outcome,
                Bytes: bytes,
                DurationMs: durationMs));
        }
        catch (Exception)
        {
            // Диагностика не должна влиять на чтение изображения.
        }
    }

    /// <summary>
    /// Записывает событие вытеснения без URL и имён файлов.
    /// </summary>
    private void RecordEviction(Eviction eviction)
    {
        if (_diagnostics is null)
        {
            return;
        }

        try
        {
            _diagnostics.Record(new OfflineDiagnostic(
                OfflineDiagnosticArea.Media,
                "Media.Evict",
                Outcome: "evicted",
                Count: eviction.Count,
                Bytes: eviction.Bytes));
        }
        catch (Exception)
        {
            // Диагностика не должна влиять на LRU.
        }
    }

    /// <summary>
    /// Проверяет абсолютный <c>http(s)</c>-адрес и возвращает его без пробелов по краям.
    /// </summary>
    private static string NormalizeUrl(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);

        var trimmed = url.Trim();

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Адрес изображения должен быть абсолютным http(s).", nameof(url));
        }

        return trimmed;
    }

    /// <summary>
    /// Считает SHA-256 адреса в нижнем hex.
    /// </summary>
    private static string HashUrl(string url) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)));

    /// <summary>
    /// Расширение по фактическому MIME-типу ответа.
    /// </summary>
    private static string? ExtensionFromContentType(string? mediaType) =>
        mediaType?.Trim().ToLowerInvariant() switch
        {
            "image/jpeg" or "image/jpg" or "image/pjpeg" => "jpg",
            "image/png" or "image/x-png" => "png",
            "image/webp" => "webp",
            "image/gif" => "gif",
            _ => null,
        };

    /// <summary>
    /// Расширение из имени файла индекса.
    /// </summary>
    private static string? ExtensionOf(string fileName)
    {
        var dot = fileName.LastIndexOf('.');

        if (dot < 0 || dot == fileName.Length - 1)
        {
            return null;
        }

        return fileName[(dot + 1)..];
    }

    /// <summary>
    /// Определяет формат по сигнатуре.
    /// </summary>
    private static string? DetectImageExtension(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 3
            && header[0] == 0xFF
            && header[1] == 0xD8
            && header[2] == 0xFF)
        {
            return "jpg";
        }

        if (header.Length >= 8
            && header[0] == 0x89
            && header[1] == 0x50
            && header[2] == 0x4E
            && header[3] == 0x47
            && header[4] == 0x0D
            && header[5] == 0x0A
            && header[6] == 0x1A
            && header[7] == 0x0A)
        {
            return "png";
        }

        if (header.Length >= 6
            && header[0] == 'G'
            && header[1] == 'I'
            && header[2] == 'F'
            && header[3] == '8'
            && (header[4] == '7' || header[4] == '9')
            && header[5] == 'a')
        {
            return "gif";
        }

        if (header.Length >= 12
            && header[0] == 'R'
            && header[1] == 'I'
            && header[2] == 'F'
            && header[3] == 'F'
            && header[8] == 'W'
            && header[9] == 'E'
            && header[10] == 'B'
            && header[11] == 'P')
        {
            return "webp";
        }

        return null;
    }

    /// <summary>
    /// Проверяет <c>Cache-Control: no-store</c> у ответа.
    /// </summary>
    private static bool HasNoStore(HttpResponseMessage response)
    {
        if (response.Headers.CacheControl?.NoStore == true)
        {
            return true;
        }

        if (!response.Headers.TryGetValues("Cache-Control", out var values))
        {
            return false;
        }

        foreach (var value in values)
        {
            if (value.Contains("no-store", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Проверяет, что хеш — 64 строчные hex-цифры.
    /// </summary>
    private static bool IsHash(string? value)
    {
        if (value is not { Length: 64 })
        {
            return false;
        }

        foreach (var character in value)
        {
            if (character is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Прошедшее время в миллисекундах по часам кэша.
    /// </summary>
    private long ElapsedMs(long started) =>
        (long)_timeProvider.GetElapsedTime(started).TotalMilliseconds;

    /// <summary>
    /// Удаляет файл, если он существует; ошибка не выходит наружу.
    /// </summary>
    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
            // Файл занят или уже удалён: следующий проход уборки попробует снова.
        }
    }

    /// <summary>
    /// Результат попытки скачать/прочитать изображение.
    /// </summary>
    private sealed record FetchResult(MediaCacheEntry? Entry, string Outcome);

    /// <summary>
    /// Итог вытеснения по лимитам.
    /// </summary>
    private sealed record Eviction(int Count, long Bytes);

    /// <summary>
    /// Корень индекса: только разрешённые поля без URL.
    /// </summary>
    private sealed class IndexDocument
    {
        /// <summary>
        /// Записи индекса.
        /// </summary>
        public List<IndexEntry>? Entries { get; init; }
    }

    /// <summary>
    /// Запись индекса без URL и содержимого.
    /// </summary>
    private sealed class IndexEntry
    {
        /// <summary>
        /// Нижний hex SHA-256 адреса.
        /// </summary>
        public string KeyHash { get; init; } = string.Empty;

        /// <summary>
        /// Имя файла в корне кэша.
        /// </summary>
        public string FileName { get; init; } = string.Empty;

        /// <summary>
        /// Размер файла в байтах.
        /// </summary>
        public long Bytes { get; init; }

        /// <summary>
        /// Момент сохранения.
        /// </summary>
        public DateTimeOffset StoredAt { get; init; }

        /// <summary>
        /// Момент последнего использования для LRU.
        /// </summary>
        public DateTimeOffset LastUsedAt { get; set; }
    }
}
