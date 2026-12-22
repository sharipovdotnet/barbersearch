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
        var cache = new SqliteLocalCache(_databasePath, new FixedTimeProvider(Now));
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
        var cache = new SqliteLocalCache(_databasePath, clock);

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
        var cache = new SqliteLocalCache(_databasePath, new FixedTimeProvider(Now));

        Assert.Null(await cache.ReadAsync<string>("public:missing"));
    }

    [Fact]
    public async Task ReadAsync_BrokenJson_ReturnsNullAndRemovesEntry()
    {
        var cache = new SqliteLocalCache(_databasePath, new FixedTimeProvider(Now));

        await cache.WriteAsync("public:broken", "value");
        await ExecuteAsync("UPDATE cache_entry SET payload = '{not-json' WHERE key = 'public:broken';");

        Assert.Null(await cache.ReadAsync<string>("public:broken"));
        Assert.Equal(0L, await CountRowsAsync("public:broken"));
    }

    [Fact]
    public async Task ReadAsync_NullValue_ReturnsEntryWithDefaultValueAndSavedAt()
    {
        var cache = new SqliteLocalCache(_databasePath, new FixedTimeProvider(Now));

        await cache.WriteAsync<string?>("public:null", null);

        var entry = await cache.ReadAsync<string?>("public:null");

        Assert.NotNull(entry);
        Assert.Null(entry!.Value);
        Assert.Equal(Now, entry.SavedAt);
    }

    [Fact]
    public async Task ClearUserDataAsync_UserAndPublicKeys_RemovesOnlyUserData()
    {
        var cache = new SqliteLocalCache(_databasePath, new FixedTimeProvider(Now));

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
        var first = new SqliteLocalCache(_databasePath, new FixedTimeProvider(Now));

        await first.WriteAsync("user:key", "survives");

        var second = new SqliteLocalCache(_databasePath, new FixedTimeProvider(Now));
        var entry = await second.ReadAsync<string>("user:key");

        Assert.NotNull(entry);
        Assert.Equal("survives", entry!.Value);
    }

    [Fact]
    public async Task CacheOperations_ConcurrentReadsAndWrites_DoNotThrow()
    {
        var cache = new SqliteLocalCache(_databasePath, new FixedTimeProvider(Now));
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
            Path.Combine(blocker, "offline-cache.db"),
            new FixedTimeProvider(Now));

        await cache.WriteAsync("user:key", "value");
        Assert.Null(await cache.ReadAsync<string>("user:key"));
        await cache.RemoveAsync("user:key");
        await cache.ClearUserDataAsync();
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
        await using var connection = new SqliteConnection(DirectConnectionString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private async Task<long> CountRowsAsync(string key)
    {
        await using var connection = new SqliteConnection(DirectConnectionString());
        await connection.OpenAsync();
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
