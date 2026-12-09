using BarberSearch.Application.BarberProfiles.SearchBarbers;
using BarberSearch.Application.Common;
using BarberSearch.Infrastructure.Postgresql;
using BarberSearch.Infrastructure.Postgresql.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Фильтр доступности по времени обязан транслироваться в SQL, а языкового предиката
/// в поиске больше нет.
/// </summary>
/// <remarks>
/// <c>ToQueryString()</c> не открывает соединение: проверяется трансляция EF Core / Npgsql.
/// Сам расчёт свободных окон идёт в C# (часовые пояса, <c>SlotGrid</c>), поэтому в SQL
/// должен попасть только предикат по готовому набору идентификаторов. Пустой набор обязан
/// стать <c>WHERE FALSE</c>, а не «фильтр не задан»: иначе keyset-страница вернула бы всех.
/// </remarks>
public class TimeSearchQueryTests
{
    private const string UnreachableConnection =
        "Host=127.0.0.1;Port=59999;Database=model_only;Username=test;Password=test";

    [Fact]
    public void AvailableProfileIdsFilter_UsesTheIdPredicate()
    {
        using var context = CreateContext();
        var repository = new BarberProfileRepository(context);
        var filter = new BarberSearchFilter(
            City: null,
            SpecializationId: null,
            HairServiceId: null,
            Date: new DateOnly(2026, 12, 14),
            Time: new TimeOnly(10, 30),
            AdditionalService: null,
            Cursor: null,
            Limit: 21,
            AvailableProfileIds: [Guid.CreateVersion7(), Guid.CreateVersion7()]);

        var sql = repository
            .ApplySearchFilters(context.BarberProfiles.AsNoTracking(), filter)
            .ToQueryString();

        Assert.Contains("availableProfileIds", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ANY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("barber_profiles", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EmptyAvailableProfileIds_ProducesWhereFalseInsteadOfWidening()
    {
        using var context = CreateContext();
        var repository = new BarberProfileRepository(context);
        var filter = new BarberSearchFilter(
            City: null,
            SpecializationId: null,
            HairServiceId: null,
            Date: new DateOnly(2026, 12, 14),
            Time: new TimeOnly(10, 30),
            AdditionalService: null,
            Cursor: null,
            Limit: 21,
            AvailableProfileIds: []);

        var sql = repository
            .ApplySearchFilters(context.BarberProfiles.AsNoTracking(), filter)
            .ToQueryString();

        // Пустой список — «не подходит ни один», а не «предикат не добавлять».
        Assert.Contains("FALSE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("availableProfileIds", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AvailableProfileIdsFilter_KeepsTheRatingOrderCursorAndLimit()
    {
        using var context = CreateContext();
        var repository = new BarberProfileRepository(context);
        var filter = new BarberSearchFilter(
            City: null,
            SpecializationId: null,
            HairServiceId: null,
            Date: new DateOnly(2026, 12, 14),
            Time: new TimeOnly(18, 0),
            AdditionalService: null,
            Cursor: new BarberSearchCursor(4.50m, Guid.CreateVersion7()),
            Limit: 21,
            AvailableProfileIds: [Guid.CreateVersion7()]);

        var sql = repository
            .BuildSearchRowsQuery(context.BarberProfiles.AsNoTracking(), filter)
            .ToQueryString();

        // Фильтрация идёт до Take: порядок и keyset-предикат остаются прежними,
        // формат курсора не меняется.
        Assert.Contains("ORDER BY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("availableProfileIds", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rating", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SearchFilters_WithoutTime_DoNotFilterByLanguage()
    {
        using var context = CreateContext();
        var repository = new BarberProfileRepository(context);
        var filter = new BarberSearchFilter(
            City: null,
            SpecializationId: null,
            HairServiceId: null,
            Date: new DateOnly(2026, 12, 14),
            Time: null,
            AdditionalService: null,
            Cursor: null,
            Limit: 21);

        var sql = repository
            .ApplySearchFilters(context.BarberProfiles.AsNoTracking(), filter)
            .ToQueryString();

        // Колонка languages остаётся в проекции сущности, но языкового предиката нет:
        // ни `@>` по массиву, ни параметра фильтра.
        Assert.DoesNotContain("@>", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("@__language", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SalonHoursBatchQuery_ReadsAllSalonsInOneQuery()
    {
        using var context = CreateContext();

        var sql = BarberProfileRepository
            .BuildSalonHoursBatchQuery(
                context,
                [Guid.CreateVersion7(), Guid.CreateVersion7()])
            .ToQueryString();

        Assert.Contains("salon_working_hours", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("salonIds", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ANY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("day_of_week", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("is_day_off", sql, StringComparison.OrdinalIgnoreCase);
    }

    private static ApplicationDbContext CreateContext()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(UnreachableConnection)
            .Options);
}
