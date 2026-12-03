using System.Text.RegularExpressions;
using BarberSearch.Infrastructure.Postgresql;
using BarberSearch.Infrastructure.Postgresql.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Часы салона читаются одной выборкой по индексу <c>salon_id</c>, без джойнов и N+1.
/// </summary>
/// <remarks>
/// <c>ToQueryString()</c> не открывает соединение: проверяется только трансляция
/// EF Core / Npgsql. Поведение рамки без базы — <see cref="SalonHoursFrameTests"/>.
/// </remarks>
public class SalonHoursQueryTests
{
    [Fact]
    public void BuildSalonHoursQuery_SelectsSalonRowsFromSingleTable()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=59999;Database=model_only;Username=test;Password=test")
            .Options;
        using var context = new ApplicationDbContext(options);
        var salonId = Guid.CreateVersion7();

        var sql = BarberProfileRepository
            .BuildSalonHoursQuery(context, salonId)
            .ToQueryString();

        // Фильтр — выбранный салон; день, выходной и вилка выбираются из той же строки.
        Assert.Contains("salon_working_hours", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("salon_id", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("day_of_week", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("is_day_off", sql, StringComparison.OrdinalIgnoreCase);

        // Один SELECT по одной таблице: без JOIN и без второго запроса на день недели.
        Assert.DoesNotContain("JOIN", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Single(Regex.Matches(
            sql,
            @"\bfrom\s+salon_working_hours\b",
            RegexOptions.IgnoreCase));
    }
}
