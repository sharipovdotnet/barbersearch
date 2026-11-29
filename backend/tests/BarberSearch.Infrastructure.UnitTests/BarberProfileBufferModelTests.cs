using System.Globalization;
using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Проверяет маппинг перерыва между клиентами <c>barber_profiles.buffer_minutes</c> без базы.
/// </summary>
/// <remarks>
/// Стиль повторяет <c>BarberRequestIndexModelTests</c>: design-time модель строится на
/// неоткрытом контексте, проверяются колонка, её тип, обязательность, default и
/// check-ограничение. Применение миграции <c>AddBarberProfileBuffer</c> и поведение
/// ограничения на реальной PostgreSQL проверяют интеграционные тесты.
/// </remarks>
public class BarberProfileBufferModelTests
{
    [Fact]
    public void BufferMinutes_IsMappedAsRequiredIntegerWithZeroDefault()
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model
            .FindEntityType(typeof(BarberProfile));
        Assert.NotNull(entity);

        var property = entity.FindProperty(nameof(BarberProfile.BufferMinutes));
        Assert.NotNull(property);

        Assert.Equal("buffer_minutes", property.GetColumnName());
        Assert.Equal(typeof(int), property.ClrType);
        Assert.Equal("integer", property.GetColumnType());

        // Профиль без настроенного перерыва получает 0: поведение прежней сетки не меняется.
        Assert.False(property.IsNullable);
        Assert.Equal(0, Convert.ToInt32(property.GetDefaultValue(), CultureInfo.InvariantCulture));
    }

    [Fact]
    public void BufferMinutes_Check_AllowsZeroToSixty()
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model
            .FindEntityType(typeof(BarberProfile));
        Assert.NotNull(entity);

        var constraint = Assert.Single(
            entity.GetCheckConstraints(),
            candidate => candidate.Name == "ck_barber_profiles_buffer_minutes");

        // Границы совпадают с Constants.MIN_BUFFER_MINUTES / MAX_BUFFER_MINUTES:
        // 0 — перерыва нет, 60 — верхний предел операционной настройки.
        Assert.Equal("buffer_minutes BETWEEN 0 AND 60", constraint.Sql);
    }

    private static ApplicationDbContext CreateContext()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Port=59999;Database=unused;Username=test;Password=test")
            .Options);
}
