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
