using BarberSearch.Domain.TelegramNotifications;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Проверяет EF-модель настроек клиентского Telegram-чата без подключения к базе: таблица,
/// первичный ключ, внешний ключ каскада, check'и кода и частичные уникальные индексы.
/// </summary>
public class ClientTelegramSettingsModelTests
{
    [Fact]
    public void TableAndColumns_MatchTheContract()
    {
        var model = BuildModel();
        var entity = model.FindEntityType(typeof(ClientTelegramSettings));

        Assert.NotNull(entity);
        Assert.Equal("client_telegram_settings", entity.GetTableName());
        Assert.Equal("pk_client_telegram_settings", entity.GetKeys().Single().GetName());
        Assert.Equal(
            nameof(ClientTelegramSettings.UserId),
            entity.FindPrimaryKey()!.Properties.Single().Name);
        Assert.Equal(
            [
                "telegram_chat_id", "telegram_link_code_expires_at", "telegram_link_code_hash",
                "telegram_linked_at", "updated_at", "user_id"
            ],
            entity.GetProperties()
                .Select(property => property.GetColumnName())
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray());
    }

    [Fact]
    public void OptionalColumnsAndHashLength_AreConfigured()
    {
        var model = BuildModel();
        var entity = model.FindEntityType(typeof(ClientTelegramSettings));

        Assert.NotNull(entity);

        var chatId = entity.FindProperty(nameof(ClientTelegramSettings.TelegramChatId));
        Assert.NotNull(chatId);
        Assert.True(chatId.IsNullable);

        var linkedAt = entity.FindProperty(nameof(ClientTelegramSettings.TelegramLinkedAt));
        Assert.NotNull(linkedAt);
        Assert.True(linkedAt.IsNullable);

        var hash = entity.FindProperty(nameof(ClientTelegramSettings.TelegramLinkCodeHash));
        Assert.NotNull(hash);
        Assert.True(hash.IsNullable);
        Assert.Equal(64, hash.GetMaxLength());
        Assert.Equal("character varying(64)", hash.GetColumnType());

        var expiresAt = entity.FindProperty(nameof(ClientTelegramSettings.TelegramLinkCodeExpiresAt));
        Assert.NotNull(expiresAt);
        Assert.True(expiresAt.IsNullable);

        var updatedAt = entity.FindProperty(nameof(ClientTelegramSettings.UpdatedAt));
        Assert.NotNull(updatedAt);
        Assert.False(updatedAt.IsNullable);
    }

    [Fact]
    public void ChecksForeignKeyAndIndexes_ArePresent()
    {
        var model = BuildModel();
        var entity = model.FindEntityType(typeof(ClientTelegramSettings));

        Assert.NotNull(entity);

        Assert.Equal(
            "(telegram_link_code_hash IS NULL) = (telegram_link_code_expires_at IS NULL)",
            Assert.Single(
                entity.GetCheckConstraints(),
                check => check.Name == "ck_client_telegram_settings_telegram_code_pair").Sql);
        Assert.Equal(
            "telegram_link_code_hash IS NULL OR char_length(telegram_link_code_hash) = 64",
            Assert.Single(
                entity.GetCheckConstraints(),
                check => check.Name == "ck_client_telegram_settings_telegram_code_hash").Sql);

        var foreignKey = Assert.Single(entity.GetForeignKeys());
        Assert.Equal(
            "fk_client_telegram_settings_users_user_id",
            foreignKey.GetConstraintName());
        Assert.Equal(DeleteBehavior.Cascade, foreignKey.DeleteBehavior);
        Assert.Equal(
            "user_id",
            Assert.Single(foreignKey.Properties).GetColumnName());

        var chat = Assert.Single(
            entity.GetIndexes(),
            index => index.GetDatabaseName() == "ux_client_telegram_settings_telegram_chat_id");
        Assert.True(chat.IsUnique);
        Assert.Equal("telegram_chat_id", Assert.Single(chat.Properties).GetColumnName());
        Assert.Equal("telegram_chat_id IS NOT NULL", chat.GetFilter());

        var code = Assert.Single(
            entity.GetIndexes(),
            index => index.GetDatabaseName() == "ux_client_telegram_settings_telegram_link_code_hash");
        Assert.True(code.IsUnique);
        Assert.Equal("telegram_link_code_hash", Assert.Single(code.Properties).GetColumnName());
        Assert.Equal("telegram_link_code_hash IS NOT NULL", code.GetFilter());
    }

    private static IModel BuildModel()
    {
        using var context = CreateContext();

        return context.GetService<IDesignTimeModel>().Model;
    }

    private static ApplicationDbContext CreateContext()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Port=59999;Database=unused;Username=test;Password=test")
            .Options);
}
