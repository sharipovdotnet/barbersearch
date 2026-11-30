using BarberSearch.Application.BarberProfiles.SearchBarbers;
using BarberSearch.Domain.Salons;
using BarberSearch.Infrastructure.Postgresql;
using BarberSearch.Infrastructure.Postgresql.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Фильтр по типу заведения обязан транслироваться в SQL по <c>salons.type</c>.
/// </summary>
/// <remarks>
/// <c>ToQueryString()</c> не открывает соединение: проверяется трансляция EF Core / Npgsql.
/// Тип заведения — свойство салона, поэтому предикат должен стать <c>EXISTS</c> по
/// <c>barber_salons</c> и <c>salons</c> с теми же условиями публичности
/// (<c>is_active</c>, <c>moderation_status</c>), что у фильтра города.
/// </remarks>
public class SalonTypeSearchQueryTests
{
    private const string UnreachableConnection =
        "Host=127.0.0.1;Port=59999;Database=model_only;Username=test;Password=test";

    [Fact]
    public void SalonTypeFilter_UsesSalonVisibilityAndType()
    {
        using var context = CreateContext();
        var repository = new BarberProfileRepository(context);
        var filter = new BarberSearchFilter(
            City: null,
            SpecializationId: null,
            HairServiceId: null,
            Date: null,
            Language: null,
            AdditionalService: null,
            Cursor: null,
            Limit: 21,
            SalonType: SalonType.BeautySalon);

        var sql = repository
            .ApplySearchFilters(context.BarberProfiles.AsNoTracking(), filter)
            .ToQueryString();

        // Фактический SQL: EXISTS (barber_salons) -> EXISTS (salons) с
        // `s.type = @salonType AND s.is_active AND s.moderation_status = 2`.
        Assert.Contains("barber_salons", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FROM salons", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("s.type", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("is_active", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("moderation_status", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("EXISTS", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SalonTypeFilter_WithoutValue_AddsNoSalonPredicate()
    {
        using var context = CreateContext();
        var repository = new BarberProfileRepository(context);
        var filter = new BarberSearchFilter(
            City: null,
            SpecializationId: null,
            HairServiceId: null,
            Date: null,
            Language: null,
            AdditionalService: null,
            Cursor: null,
            Limit: 21);

        var sql = repository
            .ApplySearchFilters(context.BarberProfiles.AsNoTracking(), filter)
            .ToQueryString();

        // Без типа заведения основной запрос остаётся на barber_profiles: ни связи
        // с салонами, ни параметра типа в нём быть не должно.
        Assert.DoesNotContain("barber_salons", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("salons", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("type", sql, StringComparison.OrdinalIgnoreCase);
    }

    private static ApplicationDbContext CreateContext()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(UnreachableConnection)
            .Options);
}
