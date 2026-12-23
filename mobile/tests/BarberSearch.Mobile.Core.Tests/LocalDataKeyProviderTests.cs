using System.Text;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Провайдер ключа локальных баз: создание только на чистой установке или при миграции
/// открытых баз, отказ поверх зашифрованных данных и преобразование сбоев хранилища в состояние.
/// </summary>
public sealed class LocalDataKeyProviderTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "klipp-key-provider-" + Guid.NewGuid().ToString("N"));

    public LocalDataKeyProviderTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public async Task ResolveAsync_NoKeyNoDatabases_CreatesAndPersists32ByteKey()
    {
        var paths = new LocalDataPaths(_directory);
        var store = new InMemoryLocalDataKeyStore();
        using var provider = new LocalDatabaseKeyProvider(paths, store);

        var first = await provider.ResolveAsync();

        Assert.Equal(LocalDataState.Ready, first.State);
        Assert.NotNull(first.Key);
        Assert.Equal(32, first.Key!.Key.Length);
        Assert.Equal(64, first.Key.RawKeyHex.Length);
        Assert.Equal(first.Key.KeyBase64, await store.TryReadAsync());

        var second = await provider.ResolveAsync();

        Assert.Equal(LocalDataState.Ready, second.State);
        Assert.Equal(first.Key.KeyBase64, second.Key!.KeyBase64);
    }

    [Fact]
    public async Task ResolveAsync_ExistingKey_ReturnsItWithoutRegenerating()
    {
        var paths = new LocalDataPaths(_directory);
        var stored = KeyFromBytes(0).KeyBase64;
        var store = new InMemoryLocalDataKeyStore(stored);
        using var provider = new LocalDatabaseKeyProvider(paths, store);

        var result = await provider.ResolveAsync();

        Assert.Equal(LocalDataState.Ready, result.State);
        Assert.Equal(stored, result.Key!.KeyBase64);
        Assert.Equal(stored, await store.TryReadAsync());
    }

    [Fact]
    public async Task ResolveAsync_MissingKeyWithEncryptedDatabase_ReturnsKeyMissingAndSavesNothing()
    {
        var paths = new LocalDataPaths(_directory);
        await File.WriteAllBytesAsync(paths.Cache, RandomNonHeaderBytes());
        var store = new InMemoryLocalDataKeyStore();
        using var provider = new LocalDatabaseKeyProvider(paths, store);

        var result = await provider.ResolveAsync();

        Assert.Equal(LocalDataState.KeyMissing, result.State);
        Assert.Null(result.Key);
        Assert.Null(await store.TryReadAsync());
    }

    [Fact]
    public async Task ResolveAsync_MissingKeyWithPlaintextDatabase_CreatesKeyForMigration()
    {
        var paths = new LocalDataPaths(_directory);
        await File.WriteAllBytesAsync(
            paths.Outbox,
            Encoding.ASCII.GetBytes("SQLite format 3\0"));
        var store = new InMemoryLocalDataKeyStore();
        using var provider = new LocalDatabaseKeyProvider(paths, store);

        var result = await provider.ResolveAsync();

        Assert.Equal(LocalDataState.Ready, result.State);
        Assert.NotNull(result.Key);
        Assert.Equal(result.Key!.KeyBase64, await store.TryReadAsync());
    }

    [Fact]
    public async Task ResolveAsync_StoredValueNotBase64_ReturnsKeyInvalidAndKeepsValue()
    {
        var paths = new LocalDataPaths(_directory);
        const string invalid = "not-base64!!!";
        var store = new InMemoryLocalDataKeyStore(invalid);
        using var provider = new LocalDatabaseKeyProvider(paths, store);

        var result = await provider.ResolveAsync();

        Assert.Equal(LocalDataState.KeyInvalid, result.State);
        Assert.Null(result.Key);
        Assert.Equal(invalid, await store.TryReadAsync());
    }

    [Fact]
    public async Task ResolveAsync_StoredKeyWrongLength_ReturnsKeyInvalidAndKeepsValue()
    {
        var paths = new LocalDataPaths(_directory);
        var invalid = Convert.ToBase64String(new byte[16]);
        var store = new InMemoryLocalDataKeyStore(invalid);
        using var provider = new LocalDatabaseKeyProvider(paths, store);

        var result = await provider.ResolveAsync();

        Assert.Equal(LocalDataState.KeyInvalid, result.State);
        Assert.Null(result.Key);
        Assert.Equal(invalid, await store.TryReadAsync());
    }

    [Fact]
    public async Task ResolveAsync_KeyStoreReadThrows_ReturnsStorageUnavailable()
    {
        var paths = new LocalDataPaths(_directory);
        using var provider = new LocalDatabaseKeyProvider(
            paths,
            new FailingKeyStore(failRead: true));

        var result = await provider.ResolveAsync();

        Assert.Equal(LocalDataState.StorageUnavailable, result.State);
        Assert.Null(result.Key);
    }

    [Fact]
    public async Task ResolveAsync_KeyStoreSaveThrows_ReturnsStorageUnavailable()
    {
        var paths = new LocalDataPaths(_directory);
        using var provider = new LocalDatabaseKeyProvider(
            paths,
            new FailingKeyStore(failSave: true));

        var result = await provider.ResolveAsync();

        Assert.Equal(LocalDataState.StorageUnavailable, result.State);
        Assert.Null(result.Key);
    }

    [Fact]
    public async Task ResolveAsync_ConcurrentCalls_CreateOneKey()
    {
        var paths = new LocalDataPaths(_directory);
        var store = new InMemoryLocalDataKeyStore();
        using var provider = new LocalDatabaseKeyProvider(paths, store);

        var results = await Task.WhenAll(provider.ResolveAsync(), provider.ResolveAsync());

        Assert.All(results, result => Assert.Equal(LocalDataState.Ready, result.State));
        Assert.Equal(results[0].Key!.KeyBase64, results[1].Key!.KeyBase64);
        Assert.Equal(results[0].Key!.KeyBase64, await store.TryReadAsync());
    }

    [Fact]
    public void ToString_Key_HidesSecret()
    {
        var key = KeyFromBytes(0);

        Assert.DoesNotContain(key.KeyBase64, key.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(key.RawKeyHex, key.ToString(), StringComparison.Ordinal);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Временный файл мог остаться занятым; уборка не должна ронять тест.
        }
        catch (UnauthorizedAccessException)
        {
            // То же для прав на удаление временного файла.
        }
    }

    private static byte[] RandomNonHeaderBytes()
    {
        var bytes = new byte[64];

        for (var index = 0; index < bytes.Length; index++)
        {
            bytes[index] = (byte)(index + 1);
        }

        return bytes;
    }

    private static LocalDatabaseKey KeyFromBytes(byte start)
    {
        var bytes = Enumerable.Range(start, 32).Select(index => (byte)index).ToArray();

        return new LocalDatabaseKey(Convert.ToBase64String(bytes), bytes);
    }

    private sealed class FailingKeyStore(bool failRead = false, bool failSave = false)
        : ILocalDataKeyStore
    {
        public Task<string?> TryReadAsync(CancellationToken ct = default) =>
            failRead
                ? Task.FromException<string?>(new InvalidOperationException("read failed"))
                : Task.FromResult<string?>(null);

        public Task SaveAsync(string keyBase64, CancellationToken ct = default) =>
            failSave
                ? Task.FromException(new InvalidOperationException("save failed"))
                : Task.CompletedTask;

        public Task RemoveAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
