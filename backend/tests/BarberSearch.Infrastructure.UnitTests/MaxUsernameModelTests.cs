using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Проверяет EF-модель имени MAX у пользователя и профиля барбера без подключения к базе:
/// колонки, длину, nullability и check-ограничения.
/// </summary>
/// <remarks>
/// Стиль повторяет <c>UserEmailModelTests</c> и <c>TelegramUsernameModelTests</c>: модель
/// строится на неоткрытом контексте. У имени MAX нет подтверждения владения, поэтому
/// колонок флага и кода здесь нет — только необязательное имя и его check-ограничение.
/// </remarks>
public class MaxUsernameModelTests
{
    [Fact]
    public void Users_MapMaxUsernameColumnWithLength()
    {
        using var context = CreateContext();
        var entity = RequireEntity(context, typeof(User));

        Assert.Equal("users", entity.GetTableName());

        var username = RequireOwnedValue(entity, "users", "MaxUsername", "max_username");

        Assert.Equal("max_username", username.GetColumnName());
        Assert.Equal(32, username.GetMaxLength());
        Assert.Equal("character varying(32)", username.GetColumnType());
        Assert.True(username.IsNullable);
    }

    [Fact]
    public void Users_HaveMaxUsernameCheckConstraint()
    {
        using var context = CreateContext();
        var entity = RequireEntity(context, typeof(User));

        var constraints = entity.GetCheckConstraints()
            .ToDictionary(constraint => constraint.Name!, constraint => constraint.Sql!);

        Assert.Equal(
            "max_username IS NULL OR (char_length(max_username) BETWEEN 5 AND 32 " +
            "AND max_username ~ '^[a-z0-9_]+$')",
            constraints["ck_users_max_username"]);
    }

    [Fact]
    public void BarberProfiles_MapMaxUsernameColumnWithLength()
    {
        using var context = CreateContext();
        var entity = RequireEntity(context, typeof(BarberProfile));

        Assert.Equal("barber_profiles", entity.GetTableName());

        var username = RequireOwnedValue(entity, "barber_profiles", "MaxUsername", "max_username");

        Assert.Equal("max_username", username.GetColumnName());
        Assert.Equal(32, username.GetMaxLength());
        Assert.Equal("character varying(32)", username.GetColumnType());
        Assert.True(username.IsNullable);
    }

    [Fact]
    public void BarberProfiles_HaveMaxUsernameCheckConstraint()
    {
        using var context = CreateContext();
        var entity = RequireEntity(context, typeof(BarberProfile));

        var constraints = entity.GetCheckConstraints()
            .ToDictionary(constraint => constraint.Name!, constraint => constraint.Sql!);

        Assert.Equal(
            "max_username IS NULL OR (char_length(max_username) BETWEEN 5 AND 32 " +
            "AND max_username ~ '^[a-z0-9_]+$')",
            constraints["ck_barber_profiles_max_username"]);
    }

    [Fact]
    public void Migration_AddMaxUsernameExistsAndSnapshotMatchesModel()
    {
        using var context = CreateContext();

        Assert.Contains(
            context.Database.GetMigrations(),
            migration => migration.EndsWith("_AddMaxUsername", StringComparison.Ordinal));

        // Снимок модели обновлён вместе с миграцией: следующая миграция не должна
        // неожиданно «находить» незакоммиченные изменения.
        Assert.False(context.Database.HasPendingModelChanges());
    }

    private static IProperty RequireOwnedValue(
        IEntityType entity,
        string table,
        string navigationName,
        string columnName)
    {
        var navigation = entity.FindNavigation(navigationName);

        Assert.NotNull(navigation);
        Assert.False(navigation.IsCollection);

        var property = navigation.TargetEntityType.FindProperty("Value");

        Assert.NotNull(property);

        var column = StoreObjectIdentifier.Table(table, null);

        Assert.Equal(columnName, property.GetColumnName(column));

        return property;
    }

    private static IEntityType RequireEntity(ApplicationDbContext context, Type clrType)
    {
        var entity = context.GetService<IDesignTimeModel>().Model.FindEntityType(clrType);

        Assert.NotNull(entity);

        return entity;
    }

    private static ApplicationDbContext CreateContext()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Port=59999;Database=unused;Username=test;Password=test")
            .Options);
}
