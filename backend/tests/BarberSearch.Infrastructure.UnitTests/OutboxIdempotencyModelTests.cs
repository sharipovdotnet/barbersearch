using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Reviews;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Проверяет маппинг ключей идемпотентности офлайн-очереди: nullable-колонки, check-длины
/// и частичные уникальные индексы в пределах владельца — без подключения к базе.
/// </summary>
public class OutboxIdempotencyModelTests
{
    [Fact]
    public void Review_HasNullableIdempotencyKeyCheckAndPartialUniqueIndex()
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model
            .FindEntityType(typeof(Review));
        Assert.NotNull(entity);

        var property = entity.FindProperty(nameof(Review.IdempotencyKey));
        Assert.NotNull(property);
        Assert.Equal("idempotency_key", property.GetColumnName());
        Assert.True(property.IsNullable);
        Assert.Equal(128, property.GetMaxLength());

        var index = Assert.Single(
            entity.GetIndexes(),
            candidate => candidate.GetDatabaseName() == "ux_reviews_user_id_idempotency_key");
        Assert.True(index.IsUnique);
        Assert.Equal("idempotency_key IS NOT NULL", index.GetFilter());
        Assert.Collection(
            index.Properties,
            item => Assert.Equal("user_id", item.GetColumnName()),
            item => Assert.Equal("idempotency_key", item.GetColumnName()));

        var constraints = entity.GetCheckConstraints()
            .ToDictionary(constraint => constraint.Name!, constraint => constraint.Sql!);
        Assert.Equal(
            "idempotency_key IS NULL OR char_length(idempotency_key) BETWEEN 1 AND 128",
            constraints["ck_reviews_idempotency_key"]);
    }

    [Fact]
    public void Booking_HasNullableCancellationIdempotencyKeyAndCheck()
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model
            .FindEntityType(typeof(Booking));
        Assert.NotNull(entity);

        var property = entity.FindProperty(nameof(Booking.CancellationIdempotencyKey));
        Assert.NotNull(property);
        Assert.Equal("cancellation_idempotency_key", property.GetColumnName());
        Assert.True(property.IsNullable);
        Assert.Equal(128, property.GetMaxLength());

        var constraints = entity.GetCheckConstraints()
            .ToDictionary(constraint => constraint.Name!, constraint => constraint.Sql!);
        Assert.Equal(
            "cancellation_idempotency_key IS NULL OR char_length(cancellation_idempotency_key) BETWEEN 1 AND 128",
            constraints["ck_bookings_cancellation_idempotency_key"]);

        Assert.DoesNotContain(
            entity.GetIndexes(),
            candidate => candidate.GetDatabaseName()?.Contains(
                "cancellation_idempotency_key",
                StringComparison.Ordinal) == true);
    }

    [Fact]
    public void Booking_HasNullableRescheduleIdempotencyKeyAndCheckWithoutIndex()
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model
            .FindEntityType(typeof(Booking));
        Assert.NotNull(entity);

        var property = entity.FindProperty(nameof(Booking.RescheduleIdempotencyKey));
        Assert.NotNull(property);
        Assert.Equal("reschedule_idempotency_key", property.GetColumnName());
        Assert.True(property.IsNullable);
        Assert.Equal(128, property.GetMaxLength());

        var constraints = entity.GetCheckConstraints()
            .ToDictionary(constraint => constraint.Name!, constraint => constraint.Sql!);
        Assert.Equal(
            "reschedule_idempotency_key IS NULL OR char_length(reschedule_idempotency_key) BETWEEN 1 AND 128",
            constraints["ck_bookings_reschedule_idempotency_key"]);

        Assert.DoesNotContain(
            entity.GetIndexes(),
            candidate => candidate.GetDatabaseName()?.Contains(
                "reschedule_idempotency_key",
                StringComparison.Ordinal) == true);
    }

    [Fact]
    public void Migration_AddBookingRescheduleIdempotency_AddsColumnAndCheckAndRollsBack()
    {
        using var context = CreateContext();
        var migrations = context.Database.GetMigrations().ToList();
        var index = migrations.FindIndex(migration =>
            migration.EndsWith("_AddBookingRescheduleIdempotency", StringComparison.Ordinal));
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

        Assert.Contains(
            "reschedule_idempotency_key character varying(128)",
            up,
            StringComparison.Ordinal);
        Assert.Contains(
            "ck_bookings_reschedule_idempotency_key",
            up,
            StringComparison.Ordinal);
        Assert.Contains(
            "DROP COLUMN reschedule_idempotency_key",
            down,
            StringComparison.Ordinal);
        Assert.Contains(
            "DROP CONSTRAINT ck_bookings_reschedule_idempotency_key",
            down,
            StringComparison.Ordinal);
    }

    private static ApplicationDbContext CreateContext()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Port=59999;Database=unused;Username=test;Password=test")
            .Options);
}
