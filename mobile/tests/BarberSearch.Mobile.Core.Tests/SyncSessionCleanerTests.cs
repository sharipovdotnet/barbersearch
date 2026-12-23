using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Очистка канонического слоя при явном выходе: только текущий владелец, no-op без
/// владельца и устойчивость к сбоям хранилища.
/// </summary>
public sealed class SyncSessionCleanerTests
{
    private static readonly Guid OwnerId = Guid.Parse("a2b00000-0000-4000-8000-000000000001");
    private static readonly Guid OtherOwnerId = Guid.Parse("a2b00000-0000-4000-8000-000000000002");

    [Fact]
    public async Task ClearCurrentOwnerAsync_OwnerPresent_ClearsOnlyThatOwnersData()
    {
        var store = new InMemorySyncStore();

        await SeedAsync(store, OwnerId);
        await SeedAsync(store, OtherOwnerId);

        var cleaner = new SyncSessionCleaner(store, new FixedOwnerProvider(OwnerId));

        await cleaner.ClearCurrentOwnerAsync();

        Assert.Equal(
            new SyncState(null, null, null, null),
            await store.GetStateAsync(OwnerId, SyncResource.Bookings));
        Assert.Equal(
            "cursor-1",
            (await store.GetStateAsync(OtherOwnerId, SyncResource.Bookings)).Cursor);
    }

    [Fact]
    public async Task ClearCurrentOwnerAsync_NoOwner_LeavesStoreUntouched()
    {
        var store = new RecordingSyncStore();
        var cleaner = new SyncSessionCleaner(store, new FixedOwnerProvider(null));

        await cleaner.ClearCurrentOwnerAsync();

        Assert.Empty(store.Cleared);
    }

    [Fact]
    public async Task ClearCurrentOwnerAsync_EmptyOwner_LeavesStoreUntouched()
    {
        var store = new RecordingSyncStore();
        var cleaner = new SyncSessionCleaner(store, new FixedOwnerProvider(Guid.Empty));

        await cleaner.ClearCurrentOwnerAsync();

        Assert.Empty(store.Cleared);
    }

    [Fact]
    public async Task ClearCurrentOwnerAsync_ExpiredSession_LeavesStoredData()
    {
        // Истечение сессии (401) не должно очищать sync: владельца для очистки нет,
        // а данные остаются за прошлым аккаунтом и чужому не видны.
        var store = new InMemorySyncStore();

        await SeedAsync(store, OwnerId);

        var cleaner = new SyncSessionCleaner(store, new FixedOwnerProvider(null));

        await cleaner.ClearCurrentOwnerAsync();

        Assert.Equal(
            "cursor-1",
            (await store.GetStateAsync(OwnerId, SyncResource.Bookings)).Cursor);
    }

    [Fact]
    public async Task ClearCurrentOwnerAsync_StoreFails_DoesNotThrow()
    {
        var store = new RecordingSyncStore(new SyncStorageException("Хранилище недоступно."));
        var cleaner = new SyncSessionCleaner(store, new FixedOwnerProvider(OwnerId));

        await cleaner.ClearCurrentOwnerAsync();

        Assert.Equal(OwnerId, Assert.Single(store.Cleared));
    }

    [Fact]
    public async Task ClearCurrentOwnerAsync_OwnerProviderFails_DoesNotThrowAndDoesNotClear()
    {
        var store = new RecordingSyncStore();
        var provider = new DelegateOwnerProvider(
            _ => throw new InvalidOperationException("Owner lookup failed."));
        var cleaner = new SyncSessionCleaner(store, provider);

        await cleaner.ClearCurrentOwnerAsync();

        Assert.Empty(store.Cleared);
    }

    [Fact]
    public async Task ClearCurrentOwnerAsync_DiagnosticsThrows_DoesNotBreakCleanup()
    {
        var store = new RecordingSyncStore(new SyncStorageException("Хранилище недоступно."));
        var cleaner = new SyncSessionCleaner(
            store,
            new FixedOwnerProvider(OwnerId),
            new ThrowingSyncDiagnostics());

        await cleaner.ClearCurrentOwnerAsync();

        Assert.Equal(OwnerId, Assert.Single(store.Cleared));
    }

    private static async Task SeedAsync(InMemorySyncStore store, Guid ownerId)
    {
        var generation = await store.BeginFullSyncAsync(ownerId, SyncResource.Bookings);

        await store.ApplyFullPageAsync(
            ownerId,
            SyncResource.Bookings,
            generation,
            "cursor-1",
            []);
        await store.CompleteFullSyncAsync(ownerId, SyncResource.Bookings, generation, "cursor-1");
    }

    private sealed class FixedOwnerProvider(Guid? owner) : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(owner);
    }

    private sealed class DelegateOwnerProvider(Func<CancellationToken, Task<Guid?>> getOwner)
        : IOutboxOwnerProvider
    {
        public Task<Guid?> GetOwnerIdAsync(CancellationToken cancellationToken = default) =>
            getOwner(cancellationToken);
    }

    private sealed class ThrowingSyncDiagnostics : ISyncDiagnostics
    {
        public void Record(SyncDiagnostic diagnostic) =>
            throw new InvalidOperationException("Журнал недоступен.");
    }

    /// <summary>
    /// Хранилище-наблюдатель: проверяет только факт и владельца очистки.
    /// </summary>
    private sealed class RecordingSyncStore(Exception? failure = null) : ISyncStore
    {
        public List<Guid> Cleared { get; } = [];

        public Task ClearOwnerAsync(Guid ownerId, CancellationToken ct = default)
        {
            Cleared.Add(ownerId);

            return failure is null ? Task.CompletedTask : Task.FromException(failure);
        }

        public Task<SyncState> GetStateAsync(
            Guid ownerId,
            SyncResource resource,
            CancellationToken ct = default) =>
            throw new NotSupportedException("Очиститель не читает состояние.");

        public Task ApplyIncrementalPageAsync(
            Guid ownerId,
            SyncResource resource,
            string? cursor,
            IReadOnlyList<SyncEntityChange> changes,
            CancellationToken ct = default) =>
            throw new NotSupportedException("Очиститель не пишет страницы.");

        public Task<string> BeginFullSyncAsync(
            Guid ownerId,
            SyncResource resource,
            CancellationToken ct = default) =>
            throw new NotSupportedException("Очиститель не начинает полную синхронизацию.");

        public Task ApplyFullPageAsync(
            Guid ownerId,
            SyncResource resource,
            string generation,
            string? nextCursor,
            IReadOnlyList<SyncEntityChange> changes,
            CancellationToken ct = default) =>
            throw new NotSupportedException("Очиститель не пишет страницы.");

        public Task CompleteFullSyncAsync(
            Guid ownerId,
            SyncResource resource,
            string generation,
            string? cursor,
            CancellationToken ct = default) =>
            throw new NotSupportedException("Очиститель не завершает синхронизацию.");
    }
}
