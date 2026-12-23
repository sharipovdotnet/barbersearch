using System.Text.Json;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Платформенный хук защиты файлов локальных баз: no-op вызывается безопасно, а сбой
/// реализации не мешает открыть зашифрованные базы.
/// </summary>
public sealed class LocalDataProtectionTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly LocalDatabaseKey TestKey = KeyFromBytes(7);

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "klipp-local-protection-" + Guid.NewGuid().ToString("N"));

    public LocalDataProtectionTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception)
        {
            // Временный каталог мог остаться занятым: это не влияет на результат теста.
        }
    }

    [Fact]
    public async Task NullLocalDataFileProtection_ProtectAsync_CompletesWithoutChanges()
    {
        var protection = new NullLocalDataFileProtection();

        await protection.ProtectAsync(Path.Combine(_directory, "offline-cache.db"));
    }

    [Fact]
    public async Task NullLocalDataFileProtection_ProtectAsync_EmptyPath_ThrowsArgumentException()
    {
        var protection = new NullLocalDataFileProtection();

        await Assert.ThrowsAsync<ArgumentException>(() => protection.ProtectAsync(" "));
    }

    [Fact]
    public async Task NullLocalDataFileProtection_ProtectAsync_Canceled_ThrowsOperationCanceledException()
    {
        var protection = new NullLocalDataFileProtection();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            protection.ProtectAsync(Path.Combine(_directory, "offline-cache.db"), cts.Token));
    }

    [Fact]
    public async Task SqliteConnectionFactory_ThrowingFileProtection_StillOpensDatabase()
    {
        var protection = new ThrowingFileProtection();
        using var factory = new SqliteConnectionFactory(
            _directory,
            TestKey,
            new FixedTimeProvider(Now),
            log: null,
            fileProtection: protection);

        var state = await factory.EnsureReadyAsync();

        Assert.Equal(LocalDataState.Ready, state);

        await using var connection = await factory.OpenAsync(LocalDatabase.Cache);

        Assert.Equal(System.Data.ConnectionState.Open, connection.State);
        Assert.True(protection.Calls > 0);
    }

    [Fact]
    public async Task SqliteConnectionFactory_EnsureReady_RecordsLocalDataMigrationWithoutSecrets()
    {
        var diagnostics = new CapturingDiagnostics();
        using var factory = new SqliteConnectionFactory(
            _directory,
            TestKey,
            new FixedTimeProvider(Now),
            log: null,
            fileProtection: null,
            diagnostics: diagnostics);

        var state = await factory.EnsureReadyAsync();

        Assert.Equal(LocalDataState.Ready, state);
        Assert.Contains(
            diagnostics.Events,
            item => item.Area == OfflineDiagnosticArea.LocalData
                && item.Event == "LocalData.Migration"
                && item.Outcome == "succeeded");

        var serialized = JsonSerializer.Serialize(diagnostics.Events);

        Assert.DoesNotContain(TestKey.KeyBase64, serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(_directory, serialized, StringComparison.OrdinalIgnoreCase);
    }

    private static LocalDatabaseKey KeyFromBytes(byte value)
    {
        var bytes = new byte[32];
        Array.Fill(bytes, value);

        return new LocalDatabaseKey(Convert.ToBase64String(bytes), bytes);
    }

    private sealed class ThrowingFileProtection : ILocalDataFileProtection
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task ProtectAsync(string databasePath, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);

            return Task.FromException(new IOException("protection-sentinel"));
        }
    }

    private sealed class CapturingDiagnostics : IOfflineDiagnostics
    {
        public List<OfflineDiagnostic> Events { get; } = [];

        public void Record(OfflineDiagnostic diagnostic) => Events.Add(diagnostic);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override long GetTimestamp() => now.UtcTicks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }
}
