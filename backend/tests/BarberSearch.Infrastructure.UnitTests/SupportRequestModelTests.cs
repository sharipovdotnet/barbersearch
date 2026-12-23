using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Проверяет маппинг индексов, check-ограничений и внешних ключей таблиц поддержки.
/// </summary>
/// <remarks>
/// Стиль повторяет <c>BarberRequestIndexModelTests</c>: модель строится на неоткрытом
/// контексте, без подключения к базе.
/// </remarks>
public class SupportRequestModelTests
{
    private static readonly bool[] ExpectedUserIndexDescending = [false, true, true];

    [Fact]
    public void SupportRequest_HasActivePartialUniqueAndQueueIndexes()
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model
            .FindEntityType(typeof(SupportRequest));
        Assert.NotNull(entity);
        Assert.Equal("support_requests", entity.GetTableName());

        var active = Assert.Single(
            entity.GetIndexes(),
            candidate => candidate.GetDatabaseName() == "ux_support_requests_active_user");
        Assert.True(active.IsUnique);
        var activeProperty = Assert.Single(active.Properties);
        Assert.Equal("UserId", activeProperty.Name);
        Assert.Equal("user_id", activeProperty.GetColumnName());
        Assert.Equal("status <> 'Closed'", active.GetFilter());

        var statusQueue = Assert.Single(
            entity.GetIndexes(),
            candidate => candidate.GetDatabaseName() == "ix_support_requests_status_last_message_at_id");
        Assert.False(statusQueue.IsUnique);
        Assert.Null(statusQueue.GetFilter());
        Assert.Collection(
            statusQueue.Properties,
            item => Assert.Equal("status", item.GetColumnName()),
            item => Assert.Equal("last_message_at", item.GetColumnName()),
            item => Assert.Equal("id", item.GetColumnName()));

        var allQueue = Assert.Single(
            entity.GetIndexes(),
            candidate => candidate.GetDatabaseName() == "ix_support_requests_last_message_at_id");
        Assert.Collection(
            allQueue.Properties,
            item => Assert.Equal("last_message_at", item.GetColumnName()),
            item => Assert.Equal("id", item.GetColumnName()));

        var userIndex = Assert.Single(
            entity.GetIndexes(),
            candidate => candidate.GetDatabaseName() == "ix_support_requests_user_id_last_message_at");
        Assert.False(userIndex.IsUnique);
        Assert.Equal(ExpectedUserIndexDescending, userIndex.IsDescending);
        Assert.Collection(
            userIndex.Properties,
            item => Assert.Equal("user_id", item.GetColumnName()),
            item => Assert.Equal("last_message_at", item.GetColumnName()),
            item => Assert.Equal("id", item.GetColumnName()));

        var idempotency = Assert.Single(
            entity.GetIndexes(),
            candidate => candidate.GetDatabaseName() == "ux_support_requests_user_id_idempotency_key");
        Assert.True(idempotency.IsUnique);
        Assert.Equal("idempotency_key IS NOT NULL", idempotency.GetFilter());
        Assert.Collection(
            idempotency.Properties,
            item => Assert.Equal("user_id", item.GetColumnName()),
            item => Assert.Equal("idempotency_key", item.GetColumnName()));
    }

    [Fact]
    public void SupportRequest_HasCheckConstraintsAndCascadingUserForeignKey()
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model
            .FindEntityType(typeof(SupportRequest));
        Assert.NotNull(entity);

        var constraints = entity.GetCheckConstraints()
            .ToDictionary(constraint => constraint.Name!, constraint => constraint.Sql!);

        Assert.Equal(4, constraints.Count);
        Assert.Equal(
            "topic IN ('Booking', 'Payment', 'Account', 'Other')",
            constraints["ck_support_requests_topic"]);
        Assert.Equal(
            "status IN ('AwaitingSupport', 'AwaitingCustomer', 'Closed')",
            constraints["ck_support_requests_status"]);
        Assert.Equal(
            "((status = 'Closed' AND closed_at IS NOT NULL) OR (status <> 'Closed' AND closed_at IS NULL))",
            constraints["ck_support_requests_closed_at"]);
        Assert.Equal(
            "idempotency_key IS NULL OR char_length(idempotency_key) BETWEEN 1 AND 128",
            constraints["ck_support_requests_idempotency_key"]);

        var foreignKey = Assert.Single(entity.GetForeignKeys());
        Assert.Equal("fk_support_requests_users_user_id", foreignKey.GetConstraintName());
        Assert.Equal(typeof(User), foreignKey.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Cascade, foreignKey.DeleteBehavior);
        Assert.Equal("user_id", Assert.Single(foreignKey.Properties).GetColumnName());
    }

    [Fact]
    public void SupportRequest_UsesXminConcurrencyToken()
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model
            .FindEntityType(typeof(SupportRequest));
        Assert.NotNull(entity);

        var concurrencyProperty = entity.FindProperty("xmin");

        Assert.NotNull(concurrencyProperty);
        Assert.True(concurrencyProperty.IsConcurrencyToken);
    }

    [Fact]
    public void SupportMessage_HasIndexesChecksAndForeignKeys()
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model
            .FindEntityType(typeof(SupportMessage));
        Assert.NotNull(entity);
        Assert.Equal("support_messages", entity.GetTableName());

        // Сообщение неизменяемо: updated_at не хранится.
        Assert.Null(entity.FindProperty("UpdatedAt"));

        var unique = Assert.Single(
            entity.GetIndexes(),
            candidate => candidate.GetDatabaseName() == "ux_support_messages_request_client_message_id");
        Assert.True(unique.IsUnique);
        Assert.Collection(
            unique.Properties,
            item => Assert.Equal("request_id", item.GetColumnName()),
            item => Assert.Equal("client_message_id", item.GetColumnName()));

        var feed = Assert.Single(
            entity.GetIndexes(),
            candidate => candidate.GetDatabaseName() == "ix_support_messages_request_created_at_id");
        Assert.Collection(
            feed.Properties,
            item => Assert.Equal("request_id", item.GetColumnName()),
            item => Assert.Equal("created_at", item.GetColumnName()),
            item => Assert.Equal("id", item.GetColumnName()));

        var authorIndex = Assert.Single(
            entity.GetIndexes(),
            candidate => candidate.GetDatabaseName() == "ix_support_messages_author_user_id");
        Assert.Equal("author_user_id", Assert.Single(authorIndex.Properties).GetColumnName());

        var constraints = entity.GetCheckConstraints()
            .ToDictionary(constraint => constraint.Name!, constraint => constraint.Sql!);
        Assert.Equal(3, constraints.Count);
        Assert.Equal(
            "sender IN ('Customer', 'Operator')",
            constraints["ck_support_messages_sender"]);
        Assert.Equal(
            "char_length(body) BETWEEN 1 AND 2000",
            constraints["ck_support_messages_body"]);
        Assert.Equal(
            "char_length(client_message_id) BETWEEN 1 AND 64",
            constraints["ck_support_messages_client_message_id"]);

        var foreignKeys = entity.GetForeignKeys()
            .ToDictionary(
                foreignKey => foreignKey.GetConstraintName()!,
                foreignKey => foreignKey);

        var requestForeignKey = foreignKeys["fk_support_messages_support_requests_request_id"];
        Assert.Equal(typeof(SupportRequest), requestForeignKey.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Cascade, requestForeignKey.DeleteBehavior);

        var authorForeignKey = foreignKeys["fk_support_messages_users_author_user_id"];
        Assert.Equal(typeof(User), authorForeignKey.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.SetNull, authorForeignKey.DeleteBehavior);
    }

    private static ApplicationDbContext CreateContext()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Port=59999;Database=unused;Username=test;Password=test")
            .Options);
}
