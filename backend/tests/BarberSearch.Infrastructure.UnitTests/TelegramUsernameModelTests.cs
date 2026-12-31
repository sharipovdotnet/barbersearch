using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Проверяет EF-модель подтверждения имени Telegram у пользователя и профиля барбера
/// без подключения к базе: колонки, длины, nullability, check-ограничения и частичные
/// уникальные индексы хеша кода.
/// </summary>
/// <remarks>
/// Стиль повторяет <c>UserEmailModelTests</c> и <c>PhotoModerationModelTests</c>: модель
/// строится на неоткрытом контексте. Хеш кода — секрет: колонка существует только для
/// поиска ожидающего подтверждения, а в проекции ответов и allowlist аудита не входит.
/// </remarks>
public class TelegramUsernameModelTests
{
    private const string HashFilter = "telegram_verification_code_hash IS NOT NULL";

    [Fact]
    public void Users_MapTelegramColumnsWithLengthsAndDefaults()
    {
        using var context = CreateContext();
        var entity = RequireEntity(context, typeof(User));

        Assert.Equal("users", entity.GetTableName());

        var username = RequireOwnedValue(entity, "users");

        Assert.Equal("telegram_username", username.GetColumnName());
        Assert.Equal(32, username.GetMaxLength());
        Assert.Equal("character varying(32)", username.GetColumnType());
        Assert.True(username.IsNullable);

        var verified = RequireProperty(entity, nameof(User.IsTelegramUsernameVerified));

        Assert.Equal("is_telegram_username_verified", verified.GetColumnName());
        Assert.Equal("boolean", verified.GetColumnType());
        Assert.False(verified.IsNullable);
        Assert.Equal(false, verified.GetDefaultValue());

        var hash = RequireProperty(entity, nameof(User.TelegramVerificationCodeHash));

        Assert.Equal("telegram_verification_code_hash", hash.GetColumnName());
        Assert.Equal(64, hash.GetMaxLength());
        Assert.Equal("character varying(64)", hash.GetColumnType());
        Assert.True(hash.IsNullable);

        var expiresAt = RequireProperty(entity, nameof(User.TelegramVerificationExpiresAt));

        Assert.Equal("telegram_verification_expires_at", expiresAt.GetColumnName());
        Assert.Equal("timestamp with time zone", expiresAt.GetColumnType());
        Assert.True(expiresAt.IsNullable);
    }

    [Fact]
    public void Users_HaveTelegramCheckConstraintsAndUniquePendingCodeIndex()
    {
        using var context = CreateContext();
        var entity = RequireEntity(context, typeof(User));

        var constraints = entity.GetCheckConstraints()
            .ToDictionary(constraint => constraint.Name!, constraint => constraint.Sql!);

        Assert.Equal(
            "telegram_username IS NULL OR (char_length(telegram_username) BETWEEN 5 AND 32 " +
            "AND telegram_username ~ '^[a-z0-9_]+$')",
            constraints["ck_users_telegram_username"]);
        Assert.Equal(
            "NOT is_telegram_username_verified OR telegram_username IS NOT NULL",
            constraints["ck_users_telegram_username_verified"]);
        Assert.Equal(
            "(telegram_verification_code_hash IS NULL) = (telegram_verification_expires_at IS NULL)",
            constraints["ck_users_telegram_verification_code"]);
        Assert.Equal(
            "telegram_verification_code_hash IS NULL OR " +
            "telegram_verification_code_hash ~ '^[0-9a-f]{64}$'",
            constraints["ck_users_telegram_verification_code_hash"]);

        var index = Assert.Single(
            entity.GetIndexes(),
            candidate => candidate.GetDatabaseName() == "ux_users_telegram_verification_code_hash");

        Assert.True(index.IsUnique);
        Assert.Equal(HashFilter, index.GetFilter());
        Assert.Equal(
            "telegram_verification_code_hash",
            Assert.Single(index.Properties).GetColumnName());
    }

    [Fact]
    public void BarberProfiles_MapTelegramColumnsWithLengthsAndDefaults()
    {
        using var context = CreateContext();
        var entity = RequireEntity(context, typeof(BarberProfile));

        Assert.Equal("barber_profiles", entity.GetTableName());

        var username = RequireOwnedValue(entity, "barber_profiles");

        Assert.Equal("telegram_username", username.GetColumnName());
        Assert.Equal(32, username.GetMaxLength());
        Assert.Equal("character varying(32)", username.GetColumnType());
        Assert.True(username.IsNullable);

        var verified = RequireProperty(entity, nameof(BarberProfile.IsTelegramUsernameVerified));

        Assert.Equal("is_telegram_username_verified", verified.GetColumnName());
        Assert.Equal("boolean", verified.GetColumnType());
        Assert.False(verified.IsNullable);
        Assert.Equal(false, verified.GetDefaultValue());

        var hash = RequireProperty(entity, nameof(BarberProfile.TelegramVerificationCodeHash));

        Assert.Equal("telegram_verification_code_hash", hash.GetColumnName());
        Assert.Equal(64, hash.GetMaxLength());
        Assert.Equal("character varying(64)", hash.GetColumnType());
        Assert.True(hash.IsNullable);

        var expiresAt = RequireProperty(entity, nameof(BarberProfile.TelegramVerificationExpiresAt));

        Assert.Equal("telegram_verification_expires_at", expiresAt.GetColumnName());
        Assert.Equal("timestamp with time zone", expiresAt.GetColumnType());
        Assert.True(expiresAt.IsNullable);
    }

    [Fact]
    public void BarberProfiles_HaveTelegramCheckConstraintsAndUniquePendingCodeIndex()
    {
        using var context = CreateContext();
        var entity = RequireEntity(context, typeof(BarberProfile));

        var constraints = entity.GetCheckConstraints()
            .ToDictionary(constraint => constraint.Name!, constraint => constraint.Sql!);

        Assert.Equal(
            "telegram_username IS NULL OR (char_length(telegram_username) BETWEEN 5 AND 32 " +
            "AND telegram_username ~ '^[a-z0-9_]+$')",
            constraints["ck_barber_profiles_telegram_username"]);
        Assert.Equal(
            "NOT is_telegram_username_verified OR telegram_username IS NOT NULL",
            constraints["ck_barber_profiles_telegram_username_verified"]);
        Assert.Equal(
            "(telegram_verification_code_hash IS NULL) = (telegram_verification_expires_at IS NULL)",
            constraints["ck_barber_profiles_telegram_verification_code"]);
        Assert.Equal(
            "telegram_verification_code_hash IS NULL OR " +
            "telegram_verification_code_hash ~ '^[0-9a-f]{64}$'",
            constraints["ck_barber_profiles_telegram_verification_code_hash"]);

        var index = Assert.Single(
            entity.GetIndexes(),
            candidate => candidate.GetDatabaseName()
                == "ux_barber_profiles_telegram_verification_code_hash");

        Assert.True(index.IsUnique);
        Assert.Equal(HashFilter, index.GetFilter());
        Assert.Equal(
            "telegram_verification_code_hash",
            Assert.Single(index.Properties).GetColumnName());
    }

    [Fact]
    public void Migration_AddTelegramUsernameExistsAndSnapshotMatchesModel()
    {
        using var context = CreateContext();

        Assert.Contains(
            context.Database.GetMigrations(),
            migration => migration.EndsWith("_AddTelegramUsername", StringComparison.Ordinal));

        // Снимок модели обновлён вместе с миграцией: следующая миграция не должна
        // неожиданно «находить» незакоммиченные изменения.
        Assert.False(context.Database.HasPendingModelChanges());
    }

    private static IProperty RequireOwnedValue(IEntityType entity, string table)
    {
        var navigation = entity.FindNavigation("TelegramUsername");

        Assert.NotNull(navigation);
        Assert.False(navigation.IsCollection);

        var property = navigation.TargetEntityType.FindProperty("Value");

        Assert.NotNull(property);

        var column = StoreObjectIdentifier.Table(table, null);

        Assert.Equal("telegram_username", property.GetColumnName(column));

        return property;
    }

    private static IEntityType RequireEntity(ApplicationDbContext context, Type clrType)
    {
        var entity = context.GetService<IDesignTimeModel>().Model.FindEntityType(clrType);

        Assert.NotNull(entity);

        return entity;
    }

    private static IProperty RequireProperty(IEntityType entity, string name)
    {
        var property = entity.FindProperty(name);

        Assert.NotNull(property);

        return property;
    }

    private static ApplicationDbContext CreateContext()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Port=59999;Database=unused;Username=test;Password=test")
            .Options);
}
