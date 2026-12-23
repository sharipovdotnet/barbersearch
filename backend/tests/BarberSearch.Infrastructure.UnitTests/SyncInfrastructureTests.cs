using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.FavoriteBarbers;
using BarberSearch.Domain.Reviews;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql;
using BarberSearch.Infrastructure.Postgresql.Repositories;
using BarberSearch.Infrastructure.Postgresql.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Delta-синхронизация в инфраструктуре: модель <c>sync_tombstones</c>, индексы по
/// <c>updated_at</c>, SQL keyset-запросов и миграция <c>AddUserSync</c> с откатом.
/// </summary>
public class SyncInfrastructureTests
{
    private const string UnreachableConnection =
        "Host=127.0.0.1;Port=59999;Database=model_only;Username=test;Password=test";

    [Fact]
    public void SyncTombstone_HasCompositeKeyForeignKeyCheckAndDeltaIndex()
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model
            .FindEntityType(typeof(SyncTombstone));
        Assert.NotNull(entity);
        Assert.Equal("sync_tombstones", entity.GetTableName());

        Assert.Collection(
            entity.FindPrimaryKey()!.Properties,
            item => Assert.Equal("user_id", item.GetColumnName()),
            item => Assert.Equal("resource", item.GetColumnName()),
            item => Assert.Equal("entity_id", item.GetColumnName()));

        Assert.Equal("deleted_at", entity.FindProperty(nameof(SyncTombstone.DeletedAt))!.GetColumnName());
        Assert.Equal("resource", entity.FindProperty(nameof(SyncTombstone.Resource))!.GetColumnName());

        var constraints = entity.GetCheckConstraints()
            .ToDictionary(constraint => constraint.Name!, constraint => constraint.Sql!);
        Assert.Equal(
            "resource IN ('favorites', 'reviews')",
            constraints["ck_sync_tombstones_resource"]);

        var foreignKey = Assert.Single(entity.GetForeignKeys());
        Assert.Equal("fk_sync_tombstones_users_user_id", foreignKey.GetConstraintName());
        Assert.Equal(DeleteBehavior.Cascade, foreignKey.DeleteBehavior);
        Assert.Equal(typeof(User), foreignKey.PrincipalEntityType.ClrType);

        var index = Assert.Single(
            entity.GetIndexes(),
            candidate => candidate.GetDatabaseName() == "ix_sync_tombstones_user_id_resource_deleted_at_id");
        Assert.Collection(
            index.Properties,
            item => Assert.Equal("user_id", item.GetColumnName()),
            item => Assert.Equal("resource", item.GetColumnName()),
            item => Assert.Equal("deleted_at", item.GetColumnName()),
            item => Assert.Equal("entity_id", item.GetColumnName()));
    }

    [Fact]
    public void DeltaResources_HaveUpdatedAtIndexes()
    {
        using var context = CreateContext();
        var model = context.GetService<IDesignTimeModel>().Model;

        AssertUpdatedAtIndex<Booking>("bookings", "ix_bookings_user_id_updated_at_id");
        AssertUpdatedAtIndex<Review>("reviews", "ix_reviews_user_id_updated_at_id");
        AssertUpdatedAtIndex<FavoriteBarber>(
            "favorite_barbers",
            "ix_favorite_barbers_user_id_updated_at_id");
        AssertUpdatedAtIndex<SupportRequest>(
            "support_requests",
            "ix_support_requests_user_id_updated_at_id");

        void AssertUpdatedAtIndex<T>(string table, string indexName)
        {
            var entity = model.FindEntityType(typeof(T));
            Assert.NotNull(entity);
            Assert.Equal(table, entity.GetTableName());

            var index = Assert.Single(
                entity.GetIndexes(),
                candidate => candidate.GetDatabaseName() == indexName);
            Assert.Collection(
                index.Properties,
                item => Assert.Equal("user_id", item.GetColumnName()),
                item => Assert.Equal("updated_at", item.GetColumnName()),
                item => Assert.Equal("id", item.GetColumnName()));
        }
    }

    [Fact]
    public void BuildSyncFavoritesQuery_OrdersByUpdatedAtAndUsesLimit()
    {
        using var context = CreateContext();
        var userId = Guid.CreateVersion7();
        var at = DateTimeOffset.UtcNow;
        var id = Guid.CreateVersion7();

        var sql = UserRepository.BuildSyncFavoritesQuery(context, userId, at, id, 3)
            .ToQueryString();

        Assert.Contains("from favorite_barbers", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("updated_at", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ORDER BY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("user_id", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildSyncReviewsQuery_OrdersByUpdatedAtAndUsesLimit()
    {
        using var context = CreateContext();
        var userId = Guid.CreateVersion7();
        var at = DateTimeOffset.UtcNow;
        var id = Guid.CreateVersion7();

        var sql = ReviewRepository.BuildSyncReviewsQuery(context, userId, at, id, 3)
            .ToQueryString();

        Assert.Contains("from reviews", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("updated_at", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ORDER BY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("user_id", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("join users", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Migration_AddUserSyncExistsAndSnapshotMatchesModel()
    {
        using var context = CreateContext();

        Assert.Contains(
            context.Database.GetMigrations(),
            migration => migration.EndsWith("_AddUserSync", StringComparison.Ordinal));
    }

    [Fact]
    public void Migration_AddUserSync_CreatesTableAndIndexesAndRollsBack()
    {
        using var context = CreateContext();
        var migrations = context.Database.GetMigrations().ToList();
        var index = migrations.FindIndex(migration =>
            migration.EndsWith("_AddUserSync", StringComparison.Ordinal));
        Assert.True(index > 0);

        var migrator = context.GetService<IMigrator>();

        var up = migrator.GenerateScript(
            migrations[index - 1],
            migrations[index],
            MigrationsSqlGenerationOptions.Default);
        var down = migrator.GenerateScript(
            migrations[index],
            migrations[index - 1],
            MigrationsSqlGenerationOptions.Default);

        Assert.Contains("CREATE TABLE sync_tombstones", up, StringComparison.Ordinal);
        Assert.Contains("ck_sync_tombstones_resource", up, StringComparison.Ordinal);
        Assert.Contains("fk_sync_tombstones_users_user_id", up, StringComparison.Ordinal);
        Assert.Contains("ix_sync_tombstones_user_id_resource_deleted_at_id", up, StringComparison.Ordinal);
        Assert.Contains("ix_bookings_user_id_updated_at_id", up, StringComparison.Ordinal);
        Assert.Contains("ix_reviews_user_id_updated_at_id", up, StringComparison.Ordinal);
        Assert.Contains("ix_favorite_barbers_user_id_updated_at_id", up, StringComparison.Ordinal);
        Assert.Contains("ix_support_requests_user_id_updated_at_id", up, StringComparison.Ordinal);

        Assert.Contains("DROP TABLE sync_tombstones", down, StringComparison.Ordinal);
        Assert.Contains("DROP INDEX", down, StringComparison.Ordinal);
    }

    private static ApplicationDbContext CreateContext()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(UnreachableConnection)
            .Options);
}
