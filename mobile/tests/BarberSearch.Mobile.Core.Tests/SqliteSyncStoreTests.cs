using System.Globalization;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Канонический слой синхронизации: схема и версия, поколения, курсоры, tombstone'ы,
/// очистка владельца, откат и fail-closed.
/// </summary>
/// <remarks>
/// Каждый тест получает свой временный каталог: файл и пул соединений не должны смешиваться
/// между тестами. Правила пишутся и читаются настоящими SQL-запросами, а не копией логики.
/// </remarks>
public sealed class SqliteSyncStoreTests : IDisposable
{
    private static readonly Guid OwnerId = Guid.Parse("a1b00000-0000-4000-8000-000000000001");
    private static readonly Guid OtherOwnerId = Guid.Parse("a1b00000-0000-4000-8000-000000000002");
    private static readonly Guid BookingId = Guid.Parse("a1b00000-0000-4000-8000-0000000000d1");
    private static readonly Guid OtherBookingId = Guid.Parse("a1b00000-0000-4000-8000-0000000000d2");
    private static readonly Guid ExtraBookingId = Guid.Parse("a1b00000-0000-4000-8000-0000000000d3");
    private static readonly Guid FavoriteId = Guid.Parse("a1b00000-0000-4000-8000-0000000000b1");
    private static readonly Guid OtherFavoriteId = Guid.Parse("a1b00000-0000-4000-8000-0000000000b2");
    private static readonly Guid GoodId = Guid.Parse("a1b00000-0000-4000-8000-0000000000c1");
    private static readonly Guid BadId = Guid.Parse("a1b00000-0000-4000-8000-0000000000c2");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly LocalDatabaseKey TestKey = new(
        "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=",
        Convert.FromBase64String("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8="));

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "klipp-sync-store-" + Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public SqliteSyncStoreTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "offline-sync.db");
    }

    [Fact]
    public async Task Database_CreatedLazilyWithSchemaVersionAndIndex()
    {
        using var store = CreateStore();

        Assert.False(File.Exists(_databasePath));

        var state = await store.GetStateAsync(OwnerId, SyncResource.Bookings);

        Assert.Equal(new SyncState(null, null, null, null), state);
        Assert.True(File.Exists(_databasePath));

        Assert.Equal(
            ["sync_entity", "sync_meta", "sync_state"],
            await TableNamesAsync());
        Assert.Equal(
            ["owner_id", "resource", "cursor", "generation", "full_generation", "full_cursor", "updated_at"],
            await ColumnNamesAsync("sync_state"));
        Assert.Equal(
            [
                "owner_id", "resource", "entity_id", "updated_at", "deleted_at", "is_deleted",
                "payload", "generation", "stored_at",
            ],
            await ColumnNamesAsync("sync_entity"));
        Assert.Equal(
            "1",
            await ScalarAsync(
                "SELECT COUNT(*) FROM sqlite_master "
                + "WHERE type = 'index' AND name = 'ix_sync_entity_owner_resource_updated';"));
        Assert.Equal(
            "1",
            await ScalarAsync("SELECT value FROM sync_meta WHERE key = 'schema_version';"));
    }

    [Fact]
    public async Task GetState_MissingRow_ReturnsDefaultState()
    {
        using var store = CreateStore();

        await store.BeginFullSyncAsync(OtherOwnerId, SyncResource.Bookings);

        Assert.Equal(
            new SyncState(null, null, null, null),
            await store.GetStateAsync(OwnerId, SyncResource.Bookings));
    }

    [Fact]
    public async Task BeginFullSync_FreshOwner_CreatesStateWithFullGenerationOnly()
    {
        using var store = CreateStore();

        var generation = await store.BeginFullSyncAsync(OwnerId, SyncResource.Reviews);

        Assert.True(Guid.TryParse(generation, out _));
        Assert.Equal(
            new SyncState(null, null, generation, null),
            await store.GetStateAsync(OwnerId, SyncResource.Reviews));
        Assert.Equal(0L, await CountEntitiesAsync(OwnerId));
    }

    [Fact]
    public async Task FullSync_Complete_StoresRowsCursorAndClearsFullState()
    {
        using var store = CreateStore();
        var generation = await store.BeginFullSyncAsync(OwnerId, SyncResource.Bookings);

        await store.ApplyFullPageAsync(
            OwnerId,
            SyncResource.Bookings,
            generation,
            "full-page-2",
            [
                Live(BookingId, Payload(BookingId, "first"), Now.AddMinutes(1)),
                Live(OtherBookingId, Payload(OtherBookingId, "second")),
            ]);
        await store.CompleteFullSyncAsync(OwnerId, SyncResource.Bookings, generation, "cursor-1");

        Assert.Equal(
            new SyncState("cursor-1", generation, null, null),
            await store.GetStateAsync(OwnerId, SyncResource.Bookings));

        var row = await ReadEntityRowAsync(OwnerId, SyncResource.Bookings, BookingId);

        Assert.NotNull(row);
        Assert.Equal(generation, row.Generation);
        Assert.Equal(0L, row.IsDeleted);
        Assert.Null(row.DeletedAt);
        Assert.Equal(Payload(BookingId, "first"), row.Payload);
        Assert.Equal("2026-12-01T10:01:00.0000000+00:00", row.UpdatedAt);
        Assert.Equal("2026-12-01T10:00:00.0000000+00:00", row.StoredAt);
        Assert.Equal(2L, await CountEntitiesAsync(OwnerId));
    }

    [Fact]
    public async Task IncrementalPage_SavesCursorAndWritesRowsWithCurrentGeneration()
    {
        using var store = CreateStore();
        var generation = await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Favorites,
            "cursor-1",
            Live(FavoriteId, Payload(FavoriteId, "old")));

        await store.ApplyIncrementalPageAsync(
            OwnerId,
            SyncResource.Favorites,
            "cursor-2",
            [
                Live(OtherFavoriteId, Payload(OtherFavoriteId, "new"), Now.AddMinutes(2)),
                Tombstone(FavoriteId, Now.AddMinutes(3)),
            ]);

        var state = await store.GetStateAsync(OwnerId, SyncResource.Favorites);

        Assert.Equal("cursor-2", state.Cursor);
        Assert.Equal(generation, state.Generation);
        Assert.Null(state.FullGeneration);
        Assert.Null(state.FullCursor);

        var live = await ReadEntityRowAsync(OwnerId, SyncResource.Favorites, OtherFavoriteId);

        Assert.NotNull(live);
        Assert.Equal(generation, live.Generation);
        Assert.Equal(0L, live.IsDeleted);
        Assert.Equal(Payload(OtherFavoriteId, "new"), live.Payload);
        Assert.Equal("2026-12-01T10:02:00.0000000+00:00", live.UpdatedAt);
        Assert.Null(live.DeletedAt);

        var tombstone = await ReadEntityRowAsync(OwnerId, SyncResource.Favorites, FavoriteId);

        Assert.NotNull(tombstone);
        Assert.Equal(generation, tombstone.Generation);
        Assert.Equal(1L, tombstone.IsDeleted);
        Assert.Null(tombstone.Payload);
        Assert.Null(tombstone.UpdatedAt);
        Assert.Equal("2026-12-01T10:03:00.0000000+00:00", tombstone.DeletedAt);
    }

    [Fact]
    public async Task IncrementalPage_EmptyChanges_StillSavesCursor()
    {
        using var store = CreateStore();

        await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Bookings,
            "cursor-1",
            Live(BookingId));

        await store.ApplyIncrementalPageAsync(OwnerId, SyncResource.Bookings, "cursor-2", []);

        Assert.Equal(
            "cursor-2",
            (await store.GetStateAsync(OwnerId, SyncResource.Bookings)).Cursor);
        Assert.Equal(1L, await CountEntitiesAsync(OwnerId));
    }

    [Fact]
    public async Task IncrementalPage_NullCursor_KeepsSavedCursor()
    {
        using var store = CreateStore();

        await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Bookings,
            "cursor-1",
            Live(BookingId));

        await store.ApplyIncrementalPageAsync(
            OwnerId,
            SyncResource.Bookings,
            cursor: null,
            [Live(OtherBookingId)]);

        var state = await store.GetStateAsync(OwnerId, SyncResource.Bookings);

        Assert.Equal("cursor-1", state.Cursor);
        Assert.Equal(2L, await CountEntitiesAsync(OwnerId));
    }

    [Fact]
    public async Task IncrementalPage_NullGeneration_CreatesGeneration()
    {
        using var store = CreateStore();

        var generation = await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Bookings,
            "cursor-1",
            Live(BookingId));

        await ExecuteAsync("UPDATE sync_state SET generation = NULL;");

        await store.ApplyIncrementalPageAsync(
            OwnerId,
            SyncResource.Bookings,
            "cursor-2",
            [Live(OtherBookingId)]);

        var state = await store.GetStateAsync(OwnerId, SyncResource.Bookings);

        Assert.NotNull(state.Generation);
        Assert.NotEqual(generation, state.Generation);
        Assert.Equal("cursor-2", state.Cursor);

        var row = await ReadEntityRowAsync(OwnerId, SyncResource.Bookings, OtherBookingId);

        Assert.NotNull(row);
        Assert.Equal(state.Generation, row.Generation);
    }

    [Fact]
    public async Task IncrementalPage_WithoutState_ThrowsStorageException()
    {
        using var store = CreateStore();

        _ = await store.GetStateAsync(OwnerId, SyncResource.Bookings);

        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.ApplyIncrementalPageAsync(
                OwnerId,
                SyncResource.Bookings,
                "cursor-1",
                [Live(BookingId)]));

        Assert.Equal(0L, await CountEntitiesAsync(OwnerId));
        Assert.Equal(
            new SyncState(null, null, null, null),
            await store.GetStateAsync(OwnerId, SyncResource.Bookings));
    }

    [Fact]
    public async Task ApplyFullPage_ForeignGeneration_ThrowsAndWritesNothing()
    {
        using var store = CreateStore();
        var generation = await store.BeginFullSyncAsync(OwnerId, SyncResource.Reviews);

        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.ApplyFullPageAsync(
                OwnerId,
                SyncResource.Reviews,
                "foreign-generation",
                "cursor-1",
                [Live(BookingId)]));

        Assert.Equal(
            new SyncState(null, null, generation, null),
            await store.GetStateAsync(OwnerId, SyncResource.Reviews));
        Assert.Equal(0L, await CountEntitiesAsync(OwnerId));
    }

    [Fact]
    public async Task CompleteFullSync_ForeignGeneration_ThrowsAndKeepsState()
    {
        using var store = CreateStore();
        var generation = await store.BeginFullSyncAsync(OwnerId, SyncResource.Reviews);

        await store.ApplyFullPageAsync(
            OwnerId,
            SyncResource.Reviews,
            generation,
            "full-cursor",
            [Live(BookingId)]);

        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.CompleteFullSyncAsync(OwnerId, SyncResource.Reviews, "foreign-generation", "cursor-1"));

        Assert.Equal(
            new SyncState(null, null, generation, "full-cursor"),
            await store.GetStateAsync(OwnerId, SyncResource.Reviews));
        Assert.Equal(1L, await CountEntitiesAsync(OwnerId));
    }

    [Fact]
    public async Task FullSync_StaleGenerationAfterComplete_IsRejected()
    {
        using var store = CreateStore();
        var generation = await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Bookings,
            "cursor-1",
            Live(BookingId));

        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.ApplyFullPageAsync(
                OwnerId,
                SyncResource.Bookings,
                generation,
                "late-cursor",
                [Live(OtherBookingId)]));
        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.CompleteFullSyncAsync(OwnerId, SyncResource.Bookings, generation, "late-cursor"));

        Assert.Equal(1L, await CountEntitiesAsync(OwnerId));
        Assert.Equal(
            new SyncState("cursor-1", generation, null, null),
            await store.GetStateAsync(OwnerId, SyncResource.Bookings));
    }

    [Fact]
    public async Task BeginFullSync_NewGeneration_KeepsOldRowsAndCurrentCursor()
    {
        using var store = CreateStore();
        var generation = await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Bookings,
            "cursor-1",
            Live(BookingId));

        var second = await store.BeginFullSyncAsync(OwnerId, SyncResource.Bookings);

        Assert.NotEqual(generation, second);
        Assert.Equal(
            new SyncState("cursor-1", generation, second, null),
            await store.GetStateAsync(OwnerId, SyncResource.Bookings));

        await store.ApplyFullPageAsync(
            OwnerId,
            SyncResource.Bookings,
            second,
            "page-1",
            [Live(OtherBookingId)]);

        var third = await store.BeginFullSyncAsync(OwnerId, SyncResource.Bookings);

        Assert.NotEqual(second, third);
        Assert.Equal(
            new SyncState("cursor-1", generation, third, null),
            await store.GetStateAsync(OwnerId, SyncResource.Bookings));

        var old = await ReadEntityRowAsync(OwnerId, SyncResource.Bookings, BookingId);

        Assert.NotNull(old);
        Assert.Equal(generation, old.Generation);
        Assert.Equal(2L, await CountEntitiesAsync(OwnerId));
    }

    [Fact]
    public async Task FullSync_Interrupted_ResumesFromFullCursorAndReplacesOldRows()
    {
        using var store = CreateStore();
        var previous = await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Bookings,
            "cursor-1",
            Live(BookingId),
            Live(OtherBookingId));

        var generation = await store.BeginFullSyncAsync(OwnerId, SyncResource.Bookings);

        await store.ApplyFullPageAsync(
            OwnerId,
            SyncResource.Bookings,
            generation,
            "full-page-1",
            [Live(ExtraBookingId)]);

        var interrupted = await store.GetStateAsync(OwnerId, SyncResource.Bookings);

        Assert.Equal(
            new SyncState("cursor-1", previous, generation, "full-page-1"),
            interrupted);
        Assert.Equal(3L, await CountEntitiesAsync(OwnerId));

        // Новый экземпляр на том же файле — имитация перезапуска процесса.
        using var resumed = CreateStore();

        Assert.Equal(interrupted, await resumed.GetStateAsync(OwnerId, SyncResource.Bookings));

        await resumed.ApplyFullPageAsync(
            OwnerId,
            SyncResource.Bookings,
            generation,
            "full-page-2",
            [Live(BookingId, Payload(BookingId, "replacement"))]);
        await resumed.CompleteFullSyncAsync(OwnerId, SyncResource.Bookings, generation, "cursor-2");

        Assert.Equal(
            new SyncState("cursor-2", generation, null, null),
            await resumed.GetStateAsync(OwnerId, SyncResource.Bookings));
        Assert.Equal(2L, await CountEntitiesAsync(OwnerId));
        Assert.Null(await ReadEntityRowAsync(OwnerId, SyncResource.Bookings, OtherBookingId));
        Assert.NotNull(await ReadEntityRowAsync(OwnerId, SyncResource.Bookings, ExtraBookingId));

        var replaced = await ReadEntityRowAsync(OwnerId, SyncResource.Bookings, BookingId);

        Assert.NotNull(replaced);
        Assert.Equal(Payload(BookingId, "replacement"), replaced.Payload);
        Assert.Equal(generation, replaced.Generation);
    }

    [Fact]
    public async Task FullSync_RepeatedPage_IsIdempotent()
    {
        using var store = CreateStore();
        var generation = await store.BeginFullSyncAsync(OwnerId, SyncResource.Bookings);
        var changes = new[] { Live(BookingId) };

        await store.ApplyFullPageAsync(
            OwnerId,
            SyncResource.Bookings,
            generation,
            "full-cursor",
            changes);
        await store.ApplyFullPageAsync(
            OwnerId,
            SyncResource.Bookings,
            generation,
            "full-cursor",
            changes);

        Assert.Equal(
            new SyncState(null, null, generation, "full-cursor"),
            await store.GetStateAsync(OwnerId, SyncResource.Bookings));
        Assert.Equal(1L, await CountEntitiesAsync(OwnerId));

        await store.CompleteFullSyncAsync(OwnerId, SyncResource.Bookings, generation, "cursor-1");

        Assert.Equal(1L, await CountEntitiesAsync(OwnerId));
        Assert.Equal("cursor-1", (await store.GetStateAsync(OwnerId, SyncResource.Bookings)).Cursor);
    }

    [Fact]
    public async Task FullSync_EmptyResult_RemovesOldRowsAndClearsCursor()
    {
        using var store = CreateStore();

        await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Bookings,
            "cursor-1",
            Live(BookingId),
            Live(OtherBookingId));

        var generation = await store.BeginFullSyncAsync(OwnerId, SyncResource.Bookings);

        await store.ApplyFullPageAsync(
            OwnerId,
            SyncResource.Bookings,
            generation,
            nextCursor: null,
            []);
        await store.CompleteFullSyncAsync(OwnerId, SyncResource.Bookings, generation, cursor: null);

        Assert.Equal(
            new SyncState(null, generation, null, null),
            await store.GetStateAsync(OwnerId, SyncResource.Bookings));
        Assert.Equal(0L, await CountEntitiesAsync(OwnerId));
    }

    [Fact]
    public async Task CompleteFullSync_DeletesOnlyRowsOfOwnerAndResource()
    {
        using var store = CreateStore();

        await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Bookings,
            "cursor-1",
            Live(BookingId));
        await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Favorites,
            "favorites-cursor",
            Live(FavoriteId));
        await SeedFullAsync(
            store,
            OtherOwnerId,
            SyncResource.Bookings,
            "other-cursor",
            Live(BookingId));

        var generation = await store.BeginFullSyncAsync(OwnerId, SyncResource.Bookings);

        await store.ApplyFullPageAsync(
            OwnerId,
            SyncResource.Bookings,
            generation,
            "cursor-2",
            [Live(OtherBookingId)]);
        await store.CompleteFullSyncAsync(OwnerId, SyncResource.Bookings, generation, "cursor-2");

        Assert.Equal(1L, await CountEntitiesAsync(OwnerId, SyncResource.Bookings));
        Assert.Null(await ReadEntityRowAsync(OwnerId, SyncResource.Bookings, BookingId));
        Assert.NotNull(await ReadEntityRowAsync(OwnerId, SyncResource.Bookings, OtherBookingId));

        Assert.Equal(
            "favorites-cursor",
            (await store.GetStateAsync(OwnerId, SyncResource.Favorites)).Cursor);
        Assert.NotNull(await ReadEntityRowAsync(OwnerId, SyncResource.Favorites, FavoriteId));

        Assert.Equal(
            "other-cursor",
            (await store.GetStateAsync(OtherOwnerId, SyncResource.Bookings)).Cursor);
        Assert.NotNull(await ReadEntityRowAsync(OtherOwnerId, SyncResource.Bookings, BookingId));
    }

    [Fact]
    public async Task Tombstone_ThenLiveWithSameId_RestoresRow()
    {
        using var store = CreateStore();

        await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Favorites,
            "cursor-1",
            Live(FavoriteId, Payload(FavoriteId, "first")));

        await store.ApplyIncrementalPageAsync(
            OwnerId,
            SyncResource.Favorites,
            "cursor-2",
            [Tombstone(FavoriteId, Now.AddMinutes(2))]);

        var deleted = await ReadEntityRowAsync(OwnerId, SyncResource.Favorites, FavoriteId);

        Assert.NotNull(deleted);
        Assert.Equal(1L, deleted.IsDeleted);
        Assert.Null(deleted.Payload);
        Assert.Equal("2026-12-01T10:02:00.0000000+00:00", deleted.DeletedAt);
        Assert.Null(deleted.UpdatedAt);

        await store.ApplyIncrementalPageAsync(
            OwnerId,
            SyncResource.Favorites,
            "cursor-3",
            [Live(FavoriteId, Payload(FavoriteId, "returned"), Now.AddMinutes(3))]);

        var restored = await ReadEntityRowAsync(OwnerId, SyncResource.Favorites, FavoriteId);

        Assert.NotNull(restored);
        Assert.Equal(0L, restored.IsDeleted);
        Assert.Null(restored.DeletedAt);
        Assert.Equal(Payload(FavoriteId, "returned"), restored.Payload);
        Assert.Equal("2026-12-01T10:03:00.0000000+00:00", restored.UpdatedAt);
        Assert.Equal(1L, await CountEntitiesAsync(OwnerId));
    }

    [Fact]
    public async Task ClearOwner_RemovesOnlyThatOwnersStatesAndRows()
    {
        using var store = CreateStore();

        await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Bookings,
            "cursor-1",
            Live(BookingId));
        await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Favorites,
            "favorites-cursor",
            Live(FavoriteId));
        await SeedFullAsync(
            store,
            OtherOwnerId,
            SyncResource.Bookings,
            "other-cursor",
            Live(OtherBookingId));

        await store.ClearOwnerAsync(OwnerId);

        Assert.Equal(
            new SyncState(null, null, null, null),
            await store.GetStateAsync(OwnerId, SyncResource.Bookings));
        Assert.Equal(
            new SyncState(null, null, null, null),
            await store.GetStateAsync(OwnerId, SyncResource.Favorites));
        Assert.Equal(0L, await CountEntitiesAsync(OwnerId));

        Assert.Equal(
            "other-cursor",
            (await store.GetStateAsync(OtherOwnerId, SyncResource.Bookings)).Cursor);
        Assert.Equal(1L, await CountEntitiesAsync(OtherOwnerId));
    }

    [Fact]
    public async Task ClearOwner_DuringFullSync_RejectsLatePageAndDoesNotResurrect()
    {
        using var store = CreateStore();

        await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Bookings,
            "cursor-1",
            Live(BookingId));

        var generation = await store.BeginFullSyncAsync(OwnerId, SyncResource.Bookings);

        await store.ApplyFullPageAsync(
            OwnerId,
            SyncResource.Bookings,
            generation,
            "full-page-1",
            [Live(OtherBookingId)]);

        await store.ClearOwnerAsync(OwnerId);

        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.ApplyFullPageAsync(
                OwnerId,
                SyncResource.Bookings,
                generation,
                "full-page-2",
                [Live(ExtraBookingId)]));
        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.CompleteFullSyncAsync(OwnerId, SyncResource.Bookings, generation, "cursor-2"));
        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.ApplyIncrementalPageAsync(
                OwnerId,
                SyncResource.Bookings,
                "cursor-3",
                [Live(ExtraBookingId)]));

        Assert.Equal(0L, await CountEntitiesAsync(OwnerId));
        Assert.Equal(
            new SyncState(null, null, null, null),
            await store.GetStateAsync(OwnerId, SyncResource.Bookings));
    }

    [Fact]
    public async Task WriteFailure_RollsBackRowsAndCursor_ThenRecovers()
    {
        using var store = CreateStore();

        await SeedFullAsync(
            store,
            OwnerId,
            SyncResource.Favorites,
            "cursor-1",
            Live(FavoriteId));

        var bad = BadId.ToString("N", CultureInfo.InvariantCulture);

        await ExecuteAsync($"""
            CREATE TRIGGER sync_test_fail
            BEFORE INSERT ON sync_entity
            WHEN NEW.entity_id = '{bad}'
            BEGIN
                SELECT RAISE(ABORT, 'fail');
            END;
            """);

        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.ApplyIncrementalPageAsync(
                OwnerId,
                SyncResource.Favorites,
                "cursor-2",
                [Live(GoodId), Live(BadId)]));

        Assert.Equal(
            "cursor-1",
            (await store.GetStateAsync(OwnerId, SyncResource.Favorites)).Cursor);
        Assert.Null(await ReadEntityRowAsync(OwnerId, SyncResource.Favorites, GoodId));
        Assert.Null(await ReadEntityRowAsync(OwnerId, SyncResource.Favorites, BadId));
        Assert.NotNull(await ReadEntityRowAsync(OwnerId, SyncResource.Favorites, FavoriteId));

        await ExecuteAsync("DROP TRIGGER sync_test_fail;");

        await store.ApplyIncrementalPageAsync(
            OwnerId,
            SyncResource.Favorites,
            "cursor-2",
            [Live(GoodId), Live(BadId)]);

        Assert.Equal(
            "cursor-2",
            (await store.GetStateAsync(OwnerId, SyncResource.Favorites)).Cursor);
        Assert.NotNull(await ReadEntityRowAsync(OwnerId, SyncResource.Favorites, GoodId));
        Assert.NotNull(await ReadEntityRowAsync(OwnerId, SyncResource.Favorites, BadId));
    }

    [Fact]
    public async Task Timestamps_AreStoredAsUtcIso8601()
    {
        using var store = CreateStore();
        var generation = await store.BeginFullSyncAsync(OwnerId, SyncResource.Favorites);
        var updated = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(2));
        var deleted = new DateTimeOffset(2026, 12, 1, 13, 30, 0, TimeSpan.FromHours(3));

        await store.ApplyFullPageAsync(
            OwnerId,
            SyncResource.Favorites,
            generation,
            "full-cursor",
            [
                Live(FavoriteId, Payload(FavoriteId), updated),
                new SyncEntityChange(OtherFavoriteId, null, deleted, true, null),
            ]);
        await store.CompleteFullSyncAsync(OwnerId, SyncResource.Favorites, generation, "cursor-1");

        var live = await ReadEntityRowAsync(OwnerId, SyncResource.Favorites, FavoriteId);
        var tombstone = await ReadEntityRowAsync(OwnerId, SyncResource.Favorites, OtherFavoriteId);

        Assert.NotNull(live);
        Assert.Equal("2026-12-01T10:00:00.0000000+00:00", live.UpdatedAt);
        Assert.Null(live.DeletedAt);
        Assert.Equal("2026-12-01T10:00:00.0000000+00:00", live.StoredAt);

        Assert.NotNull(tombstone);
        Assert.Null(tombstone.UpdatedAt);
        Assert.Equal("2026-12-01T10:30:00.0000000+00:00", tombstone.DeletedAt);
        Assert.Equal("2026-12-01T10:00:00.0000000+00:00", tombstone.StoredAt);

        var state = await ReadStateRowAsync(OwnerId, SyncResource.Favorites);

        Assert.NotNull(state);
        Assert.Equal("2026-12-01T10:00:00.0000000+00:00", state.UpdatedAt);
    }

    [Theory]
    [InlineData("2")]
    [InlineData("0")]
    [InlineData("unknown")]
    public async Task UnsupportedSchemaVersion_FailsClosedAndKeepsData(string version)
    {
        using var first = CreateStore();

        await SeedFullAsync(
            first,
            OwnerId,
            SyncResource.Bookings,
            "cursor-1",
            Live(BookingId));

        await ExecuteAsync($"UPDATE sync_meta SET value = '{version}' WHERE key = 'schema_version';");

        using var store = CreateStore();

        Assert.Equal(
            new SyncState(null, null, null, null),
            await store.GetStateAsync(OwnerId, SyncResource.Bookings));

        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.ApplyIncrementalPageAsync(
                OwnerId,
                SyncResource.Bookings,
                "cursor-2",
                [Live(OtherBookingId)]));
        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.BeginFullSyncAsync(OwnerId, SyncResource.Bookings));
        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.ClearOwnerAsync(OwnerId));

        Assert.Equal(1L, await CountEntitiesAsync(OwnerId));
        Assert.Equal("cursor-1", (await ReadStateRowAsync(OwnerId, SyncResource.Bookings))!.Cursor);
        Assert.Equal(
            version,
            await ScalarAsync("SELECT value FROM sync_meta WHERE key = 'schema_version';"));
    }

    [Fact]
    public async Task UnavailablePath_ReadsDefaultAndWritesThrowStorageException()
    {
        var blocker = Path.Combine(_directory, "blocker");
        await File.WriteAllTextAsync(blocker, "not a directory");

        using var store = new SqliteSyncStore(
            new SqliteConnectionFactory(blocker, TestKey, new FixedTimeProvider(Now)),
            new FixedTimeProvider(Now));

        Assert.Equal(
            new SyncState(null, null, null, null),
            await store.GetStateAsync(OwnerId, SyncResource.Bookings));

        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.BeginFullSyncAsync(OwnerId, SyncResource.Bookings));
        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.ClearOwnerAsync(OwnerId));
    }

    [Fact]
    public async Task InMemoryStore_FullSyncAndClear_BehavesLikeSqliteStore()
    {
        var store = new InMemorySyncStore(new FixedTimeProvider(Now));
        var generation = await store.BeginFullSyncAsync(OwnerId, SyncResource.Favorites);

        Assert.Equal(
            new SyncState(null, null, generation, null),
            await store.GetStateAsync(OwnerId, SyncResource.Favorites));

        await store.ApplyFullPageAsync(
            OwnerId,
            SyncResource.Favorites,
            generation,
            "full-cursor",
            [Live(FavoriteId)]);
        await store.CompleteFullSyncAsync(OwnerId, SyncResource.Favorites, generation, "cursor-1");

        Assert.Equal(
            new SyncState("cursor-1", generation, null, null),
            await store.GetStateAsync(OwnerId, SyncResource.Favorites));

        await store.ApplyIncrementalPageAsync(
            OwnerId,
            SyncResource.Favorites,
            "cursor-2",
            [Tombstone(FavoriteId)]);

        Assert.Equal(
            "cursor-2",
            (await store.GetStateAsync(OwnerId, SyncResource.Favorites)).Cursor);

        await store.ClearOwnerAsync(OwnerId);

        Assert.Equal(
            new SyncState(null, null, null, null),
            await store.GetStateAsync(OwnerId, SyncResource.Favorites));
    }

    [Fact]
    public async Task InMemoryStore_StalePageAfterClear_ThrowsStorageException()
    {
        var store = new InMemorySyncStore(new FixedTimeProvider(Now));
        var generation = await store.BeginFullSyncAsync(OwnerId, SyncResource.Bookings);

        await store.ClearOwnerAsync(OwnerId);

        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.ApplyIncrementalPageAsync(
                OwnerId,
                SyncResource.Bookings,
                "cursor-1",
                [Live(BookingId)]));
        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.ApplyFullPageAsync(
                OwnerId,
                SyncResource.Bookings,
                generation,
                "cursor-1",
                [Live(BookingId)]));
        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.CompleteFullSyncAsync(OwnerId, SyncResource.Bookings, generation, "cursor-1"));
    }

    [Fact]
    public async Task InMemoryStore_ForeignGeneration_ThrowsStorageException()
    {
        var store = new InMemorySyncStore(new FixedTimeProvider(Now));
        var generation = await store.BeginFullSyncAsync(OwnerId, SyncResource.Reviews);

        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.ApplyFullPageAsync(
                OwnerId,
                SyncResource.Reviews,
                "foreign-generation",
                "cursor-1",
                [Live(BookingId)]));
        await Assert.ThrowsAsync<SyncStorageException>(() =>
            store.CompleteFullSyncAsync(OwnerId, SyncResource.Reviews, "foreign-generation", "cursor-1"));
        Assert.Equal(
            new SyncState(null, null, generation, null),
            await store.GetStateAsync(OwnerId, SyncResource.Reviews));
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
            // Временный файл мог остаться занятым; уборка не должна ронять тест.
        }
        catch (UnauthorizedAccessException)
        {
            // То же для прав на удаление временного каталога.
        }
    }

    private static SyncEntityChange Live(
        Guid id,
        string? payload = null,
        DateTimeOffset? updatedAt = null) =>
        new(id, updatedAt ?? Now, null, false, payload ?? Payload(id));

    private static SyncEntityChange Tombstone(Guid id, DateTimeOffset? deletedAt = null) =>
        new(id, null, deletedAt ?? Now, true, null);

    private static string Payload(Guid id, string marker = "live") =>
        "{\"id\":\"" + id.ToString("N", CultureInfo.InvariantCulture) + "\",\"marker\":\"" + marker + "\"}";

    private static async Task<string> SeedFullAsync(
        SqliteSyncStore store,
        Guid ownerId,
        SyncResource resource,
        string? cursor,
        params SyncEntityChange[] changes)
    {
        var generation = await store.BeginFullSyncAsync(ownerId, resource);

        await store.ApplyFullPageAsync(
            ownerId,
            resource,
            generation,
            nextCursor: cursor,
            changes);
        await store.CompleteFullSyncAsync(ownerId, resource, generation, cursor);

        return generation;
    }

    private SqliteSyncStore CreateStore(TimeProvider? timeProvider = null)
    {
        var clock = timeProvider ?? new FixedTimeProvider(Now);

        return new SqliteSyncStore(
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

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = await OpenDirectAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private async Task<string?> ScalarAsync(string sql)
    {
        await using var connection = await OpenDirectAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        var result = await command.ExecuteScalarAsync();

        return result is null or DBNull ? null : Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    private async Task<List<string>> TableNamesAsync()
    {
        await using var connection = await OpenDirectAsync();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT name FROM sqlite_master "
            + "WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
        using var reader = await command.ExecuteReaderAsync();
        var names = new List<string>();

        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private async Task<List<string>> ColumnNamesAsync(string table)
    {
        await using var connection = await OpenDirectAsync();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT name FROM pragma_table_info('{table}') ORDER BY cid;";
        using var reader = await command.ExecuteReaderAsync();
        var names = new List<string>();

        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private async Task<long> CountEntitiesAsync(Guid ownerId, SyncResource? resource = null)
    {
        await using var connection = await OpenDirectAsync();
        using var command = connection.CreateCommand();
        command.CommandText = resource is null
            ? "SELECT COUNT(*) FROM sync_entity WHERE owner_id = $owner;"
            : "SELECT COUNT(*) FROM sync_entity WHERE owner_id = $owner AND resource = $resource;";
        command.Parameters.AddWithValue("$owner", ownerId.ToString("N", CultureInfo.InvariantCulture));

        if (resource is not null)
        {
            command.Parameters.AddWithValue("$resource", SyncResourceNames.Name(resource.Value));
        }

        var result = await command.ExecuteScalarAsync();

        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private async Task<StateRow?> ReadStateRowAsync(Guid ownerId, SyncResource resource)
    {
        await using var connection = await OpenDirectAsync();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT cursor, generation, full_generation, full_cursor, updated_at "
            + "FROM sync_state WHERE owner_id = $owner AND resource = $resource;";
        command.Parameters.AddWithValue("$owner", ownerId.ToString("N", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$resource", SyncResourceNames.Name(resource));
        using var reader = await command.ExecuteReaderAsync();

        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new StateRow(
            reader.IsDBNull(0) ? null : reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4));
    }

    private async Task<EntityRow?> ReadEntityRowAsync(Guid ownerId, SyncResource resource, Guid entityId)
    {
        await using var connection = await OpenDirectAsync();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT owner_id, resource, entity_id, updated_at, deleted_at, is_deleted, "
            + "payload, generation, stored_at FROM sync_entity "
            + "WHERE owner_id = $owner AND resource = $resource AND entity_id = $entity;";
        command.Parameters.AddWithValue("$owner", ownerId.ToString("N", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$resource", SyncResourceNames.Name(resource));
        command.Parameters.AddWithValue("$entity", entityId.ToString("N", CultureInfo.InvariantCulture));
        using var reader = await command.ExecuteReaderAsync();

        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new EntityRow(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetInt64(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8));
    }

    private string DirectConnectionString() => new SqliteConnectionStringBuilder
    {
        DataSource = _databasePath,
        Pooling = false,
    }.ToString();

    private sealed record StateRow(
        string? Cursor,
        string? Generation,
        string? FullGeneration,
        string? FullCursor,
        string UpdatedAt);

    private sealed record EntityRow(
        string OwnerId,
        string Resource,
        string EntityId,
        string? UpdatedAt,
        string? DeletedAt,
        long IsDeleted,
        string? Payload,
        string Generation,
        string StoredAt);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
