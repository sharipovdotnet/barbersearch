using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Очиститель пользовательского кэша при завершении сессии.
/// </summary>
public sealed class SessionCacheCleanerTests
{
    [Fact]
    public async Task ClearAsync_UserAndPublicEntries_RemovesOnlyUserSpace()
    {
        var cache = new InMemoryLocalCache();

        await cache.WriteAsync("user:me", "user-value");
        await cache.WriteAsync("user:bookings:upcoming", "bookings");
        await cache.WriteAsync("public:catalog:specializations", "catalog");

        var cleaner = new SessionCacheCleaner(cache);

        await cleaner.ClearAsync();

        Assert.Null(await cache.ReadAsync<string>("user:me"));
        Assert.Null(await cache.ReadAsync<string>("user:bookings:upcoming"));
        Assert.Equal(
            "catalog",
            (await cache.ReadAsync<string>("public:catalog:specializations"))?.Value);
    }
}
