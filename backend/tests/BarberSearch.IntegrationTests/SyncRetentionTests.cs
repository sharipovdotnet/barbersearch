using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BarberSearch.Application.Sync;
using BarberSearch.Contracts.Sync;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Infrastructure.Postgresql;
using BarberSearch.Infrastructure.Postgresql.Sync;
using BarberSearch.Web.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Retention tombstone на реальной PostgreSQL: очистка удаляет только старые строки,
/// старый курсор получает <c>409 sync.cursor.reset</c>, свежий и полная выдача работают.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class SyncRetentionTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresFixture _database;

    public SyncRetentionTests(PostgresFixture database)
    {
        _database = database;
    }

    [Fact(Timeout = 180_000)]
    public async Task Cleanup_DeletesOnlyTombstonesOlderThanRetentionAndKeepsFresh()
    {
        await using var app = await TestApp.StartAsync(_database);
        var user = await app.CreateUserAsync($"sync-cleanup-{Guid.NewGuid():N}@barbersearch.test");
        var oldEntityId = Guid.CreateVersion7();
        var freshEntityId = Guid.CreateVersion7();

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.SyncTombstones.Add(SyncTombstone.Create(
                user.Id,
                SyncResources.Tombstoned.Favorites,
                oldEntityId,
                DateTimeOffset.UtcNow.AddDays(-120)));
            db.SyncTombstones.Add(SyncTombstone.Create(
                user.Id,
                SyncResources.Tombstoned.Favorites,
                freshEntityId,
                DateTimeOffset.UtcNow.AddDays(-10)));
            await db.SaveChangesAsync();
        }

        var cleanup = app.Services.GetRequiredService<SyncTombstoneCleanupService>();
        var removed = await cleanup.CleanupOnceAsync(CancellationToken.None);

        Assert.Equal(1, removed);

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var remaining = await db.SyncTombstones
                .AsNoTracking()
                .Where(tombstone => tombstone.UserId == user.Id)
                .Select(tombstone => tombstone.EntityId)
                .ToListAsync();
            Assert.Equal([freshEntityId], remaining);
        }
    }

    [Fact(Timeout = 180_000)]
    public async Task Sync_StaleCursorReturns409Reset_FreshCursorAndFullSyncSucceed()
    {
        await using var app = await TestApp.StartAsync(_database);
        var user = await app.CreateUserAsync($"sync-cursor-{Guid.NewGuid():N}@barbersearch.test");

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.SyncTombstones.Add(SyncTombstone.Create(
                user.Id,
                SyncResources.Tombstoned.Favorites,
                Guid.CreateVersion7(),
                DateTimeOffset.UtcNow.AddDays(-120)));
            await db.SaveChangesAsync();
        }

        await app.AuthenticateAsync(user.Email.Value);

        using (var full = await app.Client.GetAsync("api/v1/sync/favorites"))
        {
            Assert.Equal(HttpStatusCode.OK, full.StatusCode);
            var page = await full.Content
                .ReadFromJsonAsync<SyncPageResponse<FavoriteBarberResponse>>(JsonOptions);
            Assert.NotNull(page);
            // Полная синхронизация не отдаёт tombstone: у клиента ещё нет старого состояния.
            Assert.Empty(page.Items);
        }

        var staleCursor = SyncCursorCodec.Encode(
            1,
            user.Id,
            SyncResources.Favorites,
            DateTimeOffset.UtcNow.AddDays(-100),
            Guid.CreateVersion7());
        using (var stale = await app.Client.GetAsync(
                   $"api/v1/sync/favorites?cursor={Uri.EscapeDataString(staleCursor)}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            var root = await ReadJsonAsync(stale);
            Assert.Contains(
                root.GetProperty("errorCodes").EnumerateArray().Select(item => item.GetString()),
                code => code == "sync.cursor.reset");
            Assert.False(root.TryGetProperty("items", out _));
        }

        var freshCursor = SyncCursorCodec.Encode(
            1,
            user.Id,
            SyncResources.Favorites,
            DateTimeOffset.UtcNow.AddDays(-1),
            Guid.CreateVersion7());
        using (var fresh = await app.Client.GetAsync(
                   $"api/v1/sync/favorites?cursor={Uri.EscapeDataString(freshCursor)}"))
        {
            Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
            var page = await fresh.Content
                .ReadFromJsonAsync<SyncPageResponse<FavoriteBarberResponse>>(JsonOptions);
            Assert.NotNull(page);
            Assert.Empty(page.Items);
        }
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);

        return document.RootElement.Clone();
    }
}
