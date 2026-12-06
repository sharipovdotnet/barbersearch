using BarberSearch.Infrastructure.Postgresql;
using BarberSearch.Infrastructure.Postgresql.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Xunit.Abstractions;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// «Моё избранное» обязано читаться одним SQL-запросом: избранное, профиль, замаскированный
/// аватар владельца и основной активный салон, свежие сверху.
/// </summary>
/// <remarks>
/// <c>ToQueryString()</c> не открывает соединение: проверяется трансляция EF Core / Npgsql.
/// Если маска аватара уедет в память или порядок станет клиентским, страница начнёт тянуть
/// строки без LIMIT и терять смысл <c>created_at DESC</c>; тест фиксирует форму SQL.
/// </remarks>
public class MyFavoritesQueryTests
{
    private const string UnreachableConnection =
        "Host=127.0.0.1;Port=59999;Database=model_only;Username=test;Password=test";

    private readonly ITestOutputHelper _output;

    public MyFavoritesQueryTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void BuildMyFavoritesQuery_JoinsFavoriteProfileAvatarAndPrimarySalonInOneQuery()
    {
        using var context = CreateContext();
        var userId = Guid.CreateVersion7();

        var sql = UserRepository.BuildMyFavoritesQuery(context, userId).ToQueryString();

        _output.WriteLine(sql);

        // Одно чтение: избранное соединяется с профилем, владельцем и основным салоном.
        Assert.Contains("favorite_barbers", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("barber_profiles", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("barber_salons", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("salons", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("users", sql, StringComparison.OrdinalIgnoreCase);

        // Основная связь салона и его публичность — те же предикаты, что в публичных чтениях.
        Assert.Contains("is_primary", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("moderation_status", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("is_active", sql, StringComparison.OrdinalIgnoreCase);

        // Аватар маскируется в SQL: скрытый или неодобренный кадр не даёт строки,
        // левое соединение подставляет NULL, а сам барбер остаётся в списке.
        Assert.Contains("LEFT JOIN", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("avatar_url", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("is_avatar_blocked", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("avatar_moderation_status", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NOT (", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("= 'Approved'", sql, StringComparison.OrdinalIgnoreCase);

        // Профиль не отфильтрован по активности/верификации: выключенный барбер остаётся
        // в закладках (клиент сам решает, что с ним делать). Оба флага только проецируются.
        Assert.Contains("is_verified", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("is_active", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildMyFavoritesQuery_OrdersByCreatedAtNewestFirst()
    {
        using var context = CreateContext();

        var sql = UserRepository.BuildMyFavoritesQuery(context, Guid.CreateVersion7())
            .ToQueryString();

        _output.WriteLine(sql);

        var orderBy = sql[sql.IndexOf("ORDER BY", StringComparison.OrdinalIgnoreCase)..];

        Assert.Contains("created_at", orderBy, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("DESC", orderBy, StringComparison.OrdinalIgnoreCase);

        // Фильтр — владелец избранного, а не user id из запроса/профиля.
        Assert.Contains("user_id", sql, StringComparison.OrdinalIgnoreCase);
    }

    private static ApplicationDbContext CreateContext()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(UnreachableConnection)
            .Options);
}
