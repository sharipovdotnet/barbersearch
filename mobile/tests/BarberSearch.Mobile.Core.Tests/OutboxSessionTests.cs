using System.Text;
using System.Text.Json;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Сессия и очередь: завершение сессии, явный выход, смена владельца и возврат владельца.
/// </summary>
/// <remarks>
/// Сессия настоящая, владелец определяется по JWT <c>sub</c>; API подменены. Это проверяет
/// связку «кэш этапа 1 / очередь / поколение сессии», а не отдельные методы.
/// </remarks>
public sealed class OutboxSessionTests
{
    private static readonly Guid OwnerId = Guid.Parse("9eb00000-0000-4000-8000-000000000001");
    private static readonly Guid OtherOwnerId = Guid.Parse("9eb00000-0000-4000-8000-000000000002");
    private static readonly Guid BarberId = Guid.Parse("9eb00000-0000-4000-8000-0000000000b1");
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SessionEnded_CacheCleared_OutboxRowsRemain()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var cache = new InMemoryLocalCache(harness.Clock);
        using var session = new TokenSession(
            new FakeTokenStore(),
            new SessionCacheCleaner(cache));

        await session.AdoptAsync(new StoredTokens(Jwt(OwnerId), "refresh"));
        await cache.WriteAsync(CacheKeys.User("probe"), "user-data");
        await harness.Store.EnqueueAsync(
            OwnerId,
            OutboxOperations.SetFavorite(BarberId, true) with { IdempotencyKey = "key-1" },
            Start);

        var ended = 0;
        session.SessionEnded += (_, _) => ended++;

        await session.ClearAsync();

        Assert.False(session.IsAuthenticated);
        Assert.Equal(1, ended);
        Assert.Null(await cache.ReadAsync<string>(CacheKeys.User("probe")));
        Assert.Equal(1, await harness.Store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task SessionCacheCleaner_ClearAsync_DoesNotTouchOutbox()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var cache = new InMemoryLocalCache(harness.Clock);
        var cleaner = new SessionCacheCleaner(cache);

        await cache.WriteAsync(CacheKeys.User("probe"), "user-data");
        await harness.Store.EnqueueAsync(
            OwnerId,
            OutboxOperations.SetFavorite(BarberId, true) with { IdempotencyKey = "key-1" },
            Start);

        await cleaner.ClearAsync();

        Assert.Null(await cache.ReadAsync<string>(CacheKeys.User("probe")));
        Assert.Equal(1, await harness.Store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task SessionEnded_ReceiptsRemain_AndExplicitOwnerClearRemovesThem()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var cache = new InMemoryLocalCache(harness.Clock);
        using var session = new TokenSession(
            new FakeTokenStore(),
            new SessionCacheCleaner(cache));

        await session.AdoptAsync(new StoredTokens(Jwt(OwnerId), "refresh"));
        await CreateReceiptAsync(harness, "key-1", Start);

        await session.ClearAsync();

        Assert.Single(await harness.Store.GetReceiptsAsync(OwnerId));

        var service = new OutboxService(
            harness.Store,
            new OutboxFixedOwnerProvider(OwnerId),
            harness.Events,
            new SessionFakeSync(),
            harness.Clock);

        await service.ClearCurrentOwnerAsync();

        Assert.Empty(await harness.Store.GetReceiptsAsync(OwnerId));
    }

    [Fact]
    public async Task ClearCurrentOwnerAsync_ExplicitLogout_RemovesOnlyCurrentOwner()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var cache = new InMemoryLocalCache(harness.Clock);
        var provider = CreateProvider(harness, cache);
        var sync = new SessionFakeSync();
        var service = new OutboxService(harness.Store, provider, harness.Events, sync, harness.Clock);

        await SignInAsync(harness, OwnerId);
        await service.EnqueueAsync(OutboxOperations.SetFavorite(BarberId, true));

        await SignInAsync(harness, OtherOwnerId);
        await service.EnqueueAsync(OutboxOperations.SetFavorite(BarberId, true));

        var removed = await service.ClearCurrentOwnerAsync();

        Assert.Equal(1, removed);
        Assert.Equal(0, await harness.Store.CountUnsentAsync(OtherOwnerId));
        Assert.Equal(1, await harness.Store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task OtherOwnerLogin_SeesNoRowsAndSendsNothing_OwnerReloginResumes()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var cache = new InMemoryLocalCache(harness.Clock);
        var provider = CreateProvider(harness, cache);
        var sync = new SessionFakeSync();
        var service = new OutboxService(harness.Store, provider, harness.Events, sync, harness.Clock);
        var engine = new OutboxSyncService(
            harness.Store,
            provider,
            harness.Connectivity,
            harness.Session,
            harness.Favorites,
            harness.Bookings,
            harness.Reviews,
            harness.Support,
            harness.Account,
            harness.Events,
            harness.Clock);

        await SignInAsync(harness, OwnerId);
        await service.EnqueueAsync(OutboxOperations.SetFavorite(BarberId, true));

        await SignInAsync(harness, OtherOwnerId);

        Assert.Empty(await service.GetOperationsAsync());

        var otherResult = await engine.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(0, otherResult.CompletedCount);
        Assert.Empty(harness.Favorites.AddCalls);
        Assert.Equal(1, await harness.Store.CountUnsentAsync(OwnerId));

        await SignInAsync(harness, OwnerId);

        Assert.Single(await service.GetOperationsAsync());

        var ownerResult = await engine.SyncAsync(OutboxSyncTrigger.AppStart);

        Assert.Equal(1, ownerResult.CompletedCount);
        Assert.Single(harness.Favorites.AddCalls);
        Assert.Equal(0, await harness.Store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task Coordinator_StartAsync_RecoversInFlightRemovesOldFailedAndRequestsSync()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);

        var oldFailed = await harness.Store.EnqueueAsync(
            OwnerId,
            OutboxOperations.SetFavorite(BarberId, true) with { IdempotencyKey = "old-key" },
            Start.AddDays(-40));
        await harness.Store.ClaimAsync(OwnerId, oldFailed.Id, Start.AddDays(-40));
        await harness.Store.MarkAsync(
            OwnerId,
            oldFailed.Id,
            OutboxOperationStatus.Failed,
            httpStatus: 400,
            errorCode: null,
            [],
            nextAttemptAt: null,
            Start.AddDays(-40));

        var inFlight = await harness.Store.EnqueueAsync(
            OwnerId,
            OutboxOperations.SetFavorite(BarberId, true) with { IdempotencyKey = "key-1" },
            Start);
        await harness.Store.ClaimAsync(OwnerId, inFlight.Id, Start);

        var sync = new SessionFakeSync();
        var outbox = new OutboxService(
            harness.Store,
            new OutboxFixedOwnerProvider(OwnerId),
            harness.Events,
            sync,
            harness.Clock);
        using var coordinator = new OutboxSyncCoordinator(
            outbox,
            sync,
            harness.Store,
            harness.Connectivity,
            harness.Session,
            harness.Clock);

        await coordinator.StartAsync();

        Assert.Contains(OutboxSyncTrigger.AppStart, sync.Triggers);

        var remaining = Assert.Single(await harness.Store.GetOperationsAsync(OwnerId));

        Assert.Equal(inFlight.Id, remaining.Id);
        Assert.Equal(OutboxOperationStatus.Pending, remaining.Status);
        Assert.Equal(1, remaining.Attempts);
        Assert.Equal("key-1", remaining.IdempotencyKey);

        harness.Connectivity.Raise(true);

        Assert.Contains(OutboxSyncTrigger.ConnectivityChanged, sync.Triggers);

        var beforeOffline = sync.Triggers.Count;

        harness.Connectivity.Raise(false);

        Assert.Equal(beforeOffline, sync.Triggers.Count);

        await harness.Session.AdoptAsync(new StoredTokens(Jwt(OwnerId), "refresh"));

        Assert.Contains(OutboxSyncTrigger.AppStart, sync.Triggers.Skip(beforeOffline));
        Assert.Equal(1, await harness.Store.CountUnsentAsync(OwnerId));
    }

    [Fact]
    public async Task Coordinator_StartAsync_CleansExpiredReceiptsAndStaleSlots()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var cache = new InMemoryLocalCache(harness.Clock);
        var staleKey = CacheKeys.Public(
            CacheKeys.BarberSlots(
                BarberId,
                Guid.Parse("9eb00000-0000-4000-8000-0000000000c1"),
                null,
                new DateOnly(2026, 12, 20)));
        var oldKey = CacheKeys.Public("old");
        var freshKey = CacheKeys.Public("fresh");

        harness.Clock.Now = Start.AddHours(-25);
        await cache.WriteAsync(staleKey, "stale");
        harness.Clock.Now = Start.AddDays(-31);
        await cache.WriteAsync(oldKey, "old");
        harness.Clock.Now = Start;
        await cache.WriteAsync(freshKey, "fresh");

        await CreateReceiptAsync(harness, "key-seen", Start.AddHours(-1));
        var seen = await harness.Store.GetReceiptsAsync(OwnerId);

        await harness.Store.MarkReceiptSeenAsync(
            OwnerId,
            Assert.Single(seen).OperationId,
            Start.AddDays(-8));
        await CreateReceiptAsync(harness, "key-any", Start.AddDays(-31));
        await CreateReceiptAsync(harness, "key-fresh", Start.AddHours(-1));

        var sync = new SessionFakeSync();
        var outbox = new OutboxService(
            harness.Store,
            new OutboxFixedOwnerProvider(OwnerId),
            harness.Events,
            sync,
            harness.Clock);
        using var coordinator = new OutboxSyncCoordinator(
            outbox,
            sync,
            harness.Store,
            harness.Connectivity,
            harness.Session,
            harness.Clock,
            cache,
            ownerProvider: new OutboxFixedOwnerProvider(OwnerId));

        await coordinator.StartAsync();

        Assert.Null(await cache.ReadAsync<string>(staleKey));
        Assert.Null(await cache.ReadAsync<string>(oldKey));
        Assert.NotNull(await cache.ReadAsync<string>(freshKey));
        Assert.Single(await harness.Store.GetReceiptsAsync(OwnerId));
    }

    [Fact]
    public async Task Coordinator_StartAsync_CleansOnlyCurrentOwnerReceipts()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        await CreateReceiptAsync(harness, OwnerId, "key-owner", Start.AddDays(-31));
        await CreateReceiptAsync(harness, OtherOwnerId, "key-other", Start.AddDays(-31));
        var sync = new SessionFakeSync();
        var outbox = new OutboxService(
            harness.Store,
            new OutboxFixedOwnerProvider(OwnerId),
            harness.Events,
            sync,
            harness.Clock);
        using var coordinator = new OutboxSyncCoordinator(
            outbox,
            sync,
            harness.Store,
            harness.Connectivity,
            harness.Session,
            harness.Clock,
            ownerProvider: new OutboxFixedOwnerProvider(OwnerId));

        await coordinator.StartAsync();

        Assert.Empty(await harness.Store.GetReceiptsAsync(OwnerId));
        Assert.Single(await harness.Store.GetReceiptsAsync(OtherOwnerId));
    }

    [Fact]
    public async Task Coordinator_StartAsync_WithoutOwner_LeavesReceipts()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        await CreateReceiptAsync(harness, OwnerId, "key-owner", Start.AddDays(-31));
        var sync = new SessionFakeSync();
        var outbox = new OutboxService(
            harness.Store,
            new OutboxFixedOwnerProvider(OwnerId),
            harness.Events,
            sync,
            harness.Clock);
        using var coordinator = new OutboxSyncCoordinator(
            outbox,
            sync,
            harness.Store,
            harness.Connectivity,
            harness.Session,
            harness.Clock);

        await coordinator.StartAsync();

        Assert.Single(await harness.Store.GetReceiptsAsync(OwnerId));
    }

    [Fact]
    public async Task Coordinator_MaintenanceTick_NotDue_DoesNotClean()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var cache = new InMemoryLocalCache(harness.Clock);
        var sync = new SessionFakeSync();
        var outbox = new OutboxService(
            harness.Store,
            new OutboxFixedOwnerProvider(OwnerId),
            harness.Events,
            sync,
            harness.Clock);
        using var coordinator = new OutboxSyncCoordinator(
            outbox,
            sync,
            harness.Store,
            harness.Connectivity,
            harness.Session,
            harness.Clock,
            cache,
            ownerProvider: new OutboxFixedOwnerProvider(OwnerId));

        await coordinator.StartAsync();
        await CreateReceiptAsync(harness, OwnerId, "key-owner", Start.AddDays(-31));

        Assert.Equal(0, await coordinator.RunMaintenanceTickAsync());
        Assert.Single(await harness.Store.GetReceiptsAsync(OwnerId));
    }

    [Fact]
    public async Task Coordinator_MaintenanceTick_AfterDay_CleansReceiptsAndSlots()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var cache = new InMemoryLocalCache(harness.Clock);
        var sync = new SessionFakeSync();
        var outbox = new OutboxService(
            harness.Store,
            new OutboxFixedOwnerProvider(OwnerId),
            harness.Events,
            sync,
            harness.Clock);
        using var coordinator = new OutboxSyncCoordinator(
            outbox,
            sync,
            harness.Store,
            harness.Connectivity,
            harness.Session,
            harness.Clock,
            cache,
            ownerProvider: new OutboxFixedOwnerProvider(OwnerId));

        await coordinator.StartAsync();
        var oldReceipt = await CreateReceiptAsync(
            harness,
            OwnerId,
            "key-old",
            Start.AddDays(-31));
        var freshReceipt = await CreateReceiptAsync(
            harness,
            OwnerId,
            "key-fresh",
            Start.AddHours(23));
        var otherOldReceipt = await CreateReceiptAsync(
            harness,
            OtherOwnerId,
            "key-other-old",
            Start.AddDays(-31));
        var oldFailed = await harness.Store.EnqueueAsync(
            OwnerId,
            OutboxOperations.SetFavorite(BarberId, true) with { IdempotencyKey = "failed-key" },
            Start.AddDays(-31));
        await harness.Store.ClaimAsync(OwnerId, oldFailed.Id, Start.AddDays(-31));
        await harness.Store.MarkAsync(
            OwnerId,
            oldFailed.Id,
            OutboxOperationStatus.Failed,
            httpStatus: 400,
            errorCode: "some.code",
            errorCodes: ["some.code"],
            nextAttemptAt: null,
            now: Start.AddDays(-31));
        var staleKey = CacheKeys.Public(
            CacheKeys.BarberSlots(
                BarberId,
                Guid.Parse("9eb00000-0000-4000-8000-0000000000c1"),
                null,
                new DateOnly(2026, 12, 20)));
        var oldGenericKey = CacheKeys.Public("old");

        harness.Clock.Now = Start.AddDays(-31);
        await cache.WriteAsync(oldGenericKey, "old");
        harness.Clock.Now = Start.AddHours(-1);
        await cache.WriteAsync(staleKey, "stale");
        harness.Clock.Now = Start.AddDays(1);

        await coordinator.RunTimerTickAsync();

        var remaining = Assert.Single(await harness.Store.GetReceiptsAsync(OwnerId));

        Assert.Equal(freshReceipt, remaining.OperationId);
        Assert.NotEqual(oldReceipt, remaining.OperationId);
        Assert.Null(await cache.ReadAsync<string>(staleKey));
        Assert.Null(await cache.ReadAsync<string>(oldGenericKey));
        Assert.Null(await harness.Store.GetOperationAsync(OwnerId, oldFailed.Id));
        Assert.Equal(
            otherOldReceipt,
            Assert.Single(await harness.Store.GetReceiptsAsync(OtherOwnerId)).OperationId);
    }

    [Fact]
    public async Task Coordinator_MaintenanceTick_WhileRunning_SkipsSecondRun()
    {
        var harness = new OutboxSyncHarness(OwnerId, Start);
        var cache = new BlockingLocalCache();
        var sync = new SessionFakeSync();
        var outbox = new OutboxService(
            harness.Store,
            new OutboxFixedOwnerProvider(OwnerId),
            harness.Events,
            sync,
            harness.Clock);
        using var coordinator = new OutboxSyncCoordinator(
            outbox,
            sync,
            harness.Store,
            harness.Connectivity,
            harness.Session,
            harness.Clock,
            cache,
            ownerProvider: new OutboxFixedOwnerProvider(OwnerId));

        await coordinator.StartAsync();
        harness.Clock.Now = Start.AddDays(1);
        cache.BlockNextRemoval();

        var first = coordinator.RunMaintenanceTickAsync();

        Assert.True(cache.Entered.Task.IsCompleted);
        Assert.Equal(0, await coordinator.RunMaintenanceTickAsync());

        cache.Release();
        Assert.Equal(0, await first);
    }

    private static OutboxOwnerProvider CreateProvider(
        OutboxSyncHarness harness,
        InMemoryLocalCache cache) =>
        new(
            harness.Session,
            cache,
            harness.Account,
            harness.Store,
            harness.Clock,
            harness.Connectivity);

    private static async Task SignInAsync(OutboxSyncHarness harness, Guid ownerId)
    {
        if (harness.Session.IsAuthenticated)
        {
            await harness.Session.ClearAsync();
        }

        await harness.Session.AdoptAsync(new StoredTokens(Jwt(ownerId), "refresh"));
    }

    private static Task<Guid> CreateReceiptAsync(
        OutboxSyncHarness harness,
        string key,
        DateTimeOffset completedAt) =>
        CreateReceiptAsync(harness, OwnerId, key, completedAt);

    private static async Task<Guid> CreateReceiptAsync(
        OutboxSyncHarness harness,
        Guid ownerId,
        string key,
        DateTimeOffset completedAt)
    {
        var request = OutboxOperations.CreateBooking(
            BarberId,
            Guid.NewGuid(),
            null,
            Guid.NewGuid(),
            new DateOnly(2026, 12, 20),
            Start,
            null,
            2400m) with { IdempotencyKey = key };
        var enqueued = await harness.Store.EnqueueAsync(ownerId, request, completedAt);
        await harness.Store.ClaimAsync(ownerId, enqueued.Id, completedAt);
        await harness.Store.CompleteWithReceiptAsync(
            ownerId,
            enqueued.Id,
            OutboxOperationKind.CreateBooking,
            enqueued.EntityKey,
            Guid.NewGuid(),
            completedAt);

        return enqueued.Id;
    }

    private static string Jwt(Guid id)
    {
        var json = JsonSerializer.Serialize(
            new Dictionary<string, string> { ["sub"] = id.ToString() });
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        return "eyJhbGciOiJIUzI1NiJ9." + encoded + ".signature";
    }

    /// <summary>
    /// Кэш, который умеет задержать первую очистку: так видно, что второй тик не запускает
    /// параллельный проход, а ждёт следующего расписания.
    /// </summary>
    private sealed class BlockingLocalCache : ILocalCache
    {
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _block;

        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void BlockNextRemoval() => _block = true;

        public void Release() => _release.TrySetResult();

        public async Task<int> RemoveOlderThanAsync(
            string? keyPrefix,
            TimeSpan maxAge,
            CancellationToken cancellationToken = default)
        {
            if (_block)
            {
                _block = false;
                Entered.TrySetResult();
                await _release.Task.ConfigureAwait(false);
            }

            return 0;
        }

        public Task<CacheEntry<T>?> ReadAsync<T>(
            string key,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<CacheEntry<T>?>(null);

        public Task WriteAsync<T>(
            string key,
            T value,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ClearUserDataAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class SessionFakeSync : IOutboxSync
    {
        public List<OutboxSyncTrigger> Triggers { get; } = [];

        public Task<OutboxSyncResult> SyncAsync(
            OutboxSyncTrigger trigger,
            CancellationToken cancellationToken = default)
        {
            Triggers.Add(trigger);

            return Task.FromResult(new OutboxSyncResult(false, false, 0, 0, 0));
        }

        public void RequestSync(OutboxSyncTrigger trigger) => Triggers.Add(trigger);
    }
}
