using System.Globalization;
using BarberSearch.Mobile.Core.Offline;
using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// SQLite-хранилище локального кэша: формат записи, перезапись, промахи и устойчивость к сбоям.
/// </summary>
/// <remarks>
/// Каждый тест получает свой временный каталог: файл SQLite и пул соединений не должны
/// смешиваться между тестами. После теста пул очищается, и каталог удаляется.
/// </remarks>
public sealed class SqliteLocalCacheTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 15, 0, TimeSpan.Zero);
    private static readonly LocalDatabaseKey TestKey = new(
        "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=",
        Convert.FromBase64String("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8="));

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "klipp-offline-tests-" + Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public SqliteLocalCacheTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "offline-cache.db");
    }

    [Fact]
    public async Task ReadAsync_WrittenDtoWithEnumAndDate_RoundTrips()
    {
        var cache = CreateCache();
        var value = new SampleDto(
            Guid.NewGuid(),
            new DateTimeOffset(2026, 12, 2, 14, 30, 0, TimeSpan.FromHours(3)),
            DayOfWeek.Thursday,
            "заметка");

        await cache.WriteAsync("public:sample", value);

        var entry = await cache.ReadAsync<SampleDto>("public:sample");

        Assert.NotNull(entry);
        Assert.Equal(value, entry!.Value);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task WriteAsync_SameKeyTwice_OverwritesValueAndSavedAt()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = CreateCache(clock);

        await cache.WriteAsync("public:key", "first");
        clock.Now = Now.AddMinutes(5);
        await cache.WriteAsync("public:key", "second");

        var entry = await cache.ReadAsync<string>("public:key");

        Assert.NotNull(entry);
        Assert.Equal("second", entry!.Value);
        Assert.Equal(Now.AddMinutes(5), entry.SavedAt);
    }

    [Fact]
    public async Task ReadAsync_MissingKey_ReturnsNull()
    {
        var cache = CreateCache();

        Assert.Null(await cache.ReadAsync<string>("public:missing"));
    }

    [Fact]
    public async Task ReadAsync_BrokenJson_ReturnsNullAndRemovesEntry()
    {
        var cache = CreateCache();

        await cache.WriteAsync("public:broken", "value");
        await ExecuteAsync("UPDATE cache_entry SET payload = '{not-json' WHERE key = 'public:broken';");

        Assert.Null(await cache.ReadAsync<string>("public:broken"));
        Assert.Equal(0L, await CountRowsAsync("public:broken"));
    }

    [Fact]
    public async Task ReadAsync_NullValue_ReturnsEntryWithDefaultValueAndSavedAt()
    {
        var cache = CreateCache();

        await cache.WriteAsync<string?>("public:null", null);

        var entry = await cache.ReadAsync<string?>("public:null");

        Assert.NotNull(entry);
        Assert.Null(entry!.Value);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task ClearUserDataAsync_UserAndPublicKeys_RemovesOnlyUserData()
    {
        var cache = CreateCache();

        await cache.WriteAsync("user:me", "user-value");
        await cache.WriteAsync("user:bookings:upcoming", "bookings");
        await cache.WriteAsync("public:catalog", "public-value");

        await cache.ClearUserDataAsync();

        Assert.Null(await cache.ReadAsync<string>("user:me"));
        Assert.Null(await cache.ReadAsync<string>("user:bookings:upcoming"));
        Assert.Equal("public-value", (await cache.ReadAsync<string>("public:catalog"))?.Value);
    }

    [Fact]
    public async Task ReadAsync_NewInstanceSameFile_ReadsSavedEntry()
    {
        var first = CreateCache();

        await first.WriteAsync("user:key", "survives");

        var second = CreateCache();
        var entry = await second.ReadAsync<string>("user:key");

        Assert.NotNull(entry);
        Assert.Equal("survives", entry!.Value);
    }

    [Fact]
    public async Task CacheOperations_ConcurrentReadsAndWrites_DoNotThrow()
    {
        var cache = CreateCache();
        var tasks = Enumerable.Range(0, 16).Select(index => Task.Run(async () =>
        {
            var key = $"user:{index % 4}";

            await cache.WriteAsync(
                key,
                new SampleDto(Guid.NewGuid(), Now.AddMinutes(index), DayOfWeek.Monday, "параллельно"));

            var entry = await cache.ReadAsync<SampleDto>(key);

            Assert.NotNull(entry);
        }));

        await Task.WhenAll(tasks);

        Assert.NotNull(await cache.ReadAsync<SampleDto>("user:0"));
    }

    [Fact]
    public async Task CacheOperations_UnavailablePath_DoNotThrow()
    {
        var blocker = Path.Combine(_directory, "blocker");

        await File.WriteAllTextAsync(blocker, "not a directory");

        var cache = new SqliteLocalCache(
            new SqliteConnectionFactory(blocker, TestKey, new FixedTimeProvider(Now)),
            new FixedTimeProvider(Now));

        await cache.WriteAsync("user:key", "value");
        Assert.Null(await cache.ReadAsync<string>("user:key"));
        await cache.RemoveAsync("user:key");
        await cache.ClearUserDataAsync();
    }

    [Fact]
    public async Task RemoveOlderThanAsync_PrefixAndMaxAge_RemovesOnlyMatchingExpired()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = CreateCache(clock);

        await cache.WriteAsync("public:slots:old", "value");
        await cache.WriteAsync("user:reschedule-slots:old", "value");
        clock.Now = Now.AddHours(2);
        await cache.WriteAsync("public:slots:new", "value");
        clock.Now = Now.AddHours(3);

        var removed = await cache.RemoveOlderThanAsync(
            "public:slots:",
            TimeSpan.FromHours(1));

        Assert.Equal(1, removed);
        Assert.Null(await cache.ReadAsync<string>("public:slots:old"));
        Assert.NotNull(await cache.ReadAsync<string>("public:slots:new"));
        Assert.NotNull(await cache.ReadAsync<string>("user:reschedule-slots:old"));
    }

    [Fact]
    public async Task RemoveOlderThanAsync_NullPrefix_RemovesExpiredEntriesOfAllKinds()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = CreateCache(clock);

        await cache.WriteAsync("public:catalog", "old");
        await cache.WriteAsync("user:me", "old");
        clock.Now = Now.AddDays(31);
        await cache.WriteAsync("public:fresh", "new");

        var removed = await cache.RemoveOlderThanAsync(null, TimeSpan.FromDays(30));

        Assert.Equal(2, removed);
        Assert.Null(await cache.ReadAsync<string>("public:catalog"));
        Assert.Null(await cache.ReadAsync<string>("user:me"));
        Assert.NotNull(await cache.ReadAsync<string>("public:fresh"));
    }

    [Fact]
    public async Task RemoveOlderThanAsync_InMemoryCache_RemovesExpiredWithPrefix()
    {
        var clock = new FixedTimeProvider(Now);
        var cache = new InMemoryLocalCache(clock);

        await cache.WriteAsync("public:slots:old", "value");
        await cache.WriteAsync("user:other", "value");
        clock.Now = Now.AddHours(2);
        await cache.WriteAsync("public:slots:kept", "value");

        var removed = await cache.RemoveOlderThanAsync(
            "public:slots:",
            TimeSpan.FromHours(1));

        Assert.Equal(1, removed);
        Assert.Null(await cache.ReadAsync<string>("public:slots:old"));
        Assert.NotNull(await cache.ReadAsync<string>("public:slots:kept"));
        Assert.NotNull(await cache.ReadAsync<string>("user:other"));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Временный файл мог остаться занятым антивирусом; уборка не должна ронять тест.
        }
        catch (UnauthorizedAccessException)
        {
            // То же для прав на удаление временного файла.
        }
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = await OpenDirectAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private async Task<long> CountRowsAsync(string key)
    {
        await using var connection = await OpenDirectAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM cache_entry WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);

        var result = await command.ExecuteScalarAsync();

        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private string DirectConnectionString() => new SqliteConnectionStringBuilder
    {
        DataSource = _databasePath,
        Pooling = false,
    }.ToString();

    private SqliteLocalCache CreateCache(TimeProvider? timeProvider = null)
    {
        var clock = timeProvider ?? new FixedTimeProvider(Now);

        return new SqliteLocalCache(
            new SqliteConnectionFactory(_directory, TestKey, clock),
            clock);
    }

    private async Task<SqliteConnection> OpenDirectAsync()
    {
        SqlCipherInitializer.EnsureInitialized();

        var connection = new SqliteConnection(DirectConnectionString());

        try
        {
            await connection.OpenAsync();

            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA key = \"x'{TestKey.RawKeyHex}'\";";
            await command.ExecuteNonQueryAsync();

            return connection;
        }
        catch
        {
            await connection.DisposeAsync();

            throw;
        }
    }

    /// <summary>
    /// DTO с перечислением, датой и строкой: проверяет настройки <c>ApiJson</c> целиком.
    /// </summary>
    private sealed record SampleDto(
        Guid Id,
        DateTimeOffset Moment,
        DayOfWeek Day,
        string? Note);

    /// <summary>
    /// Фиксированные часы: момент сохранения проверяется точно, без зависимости от системного.
    /// </summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
