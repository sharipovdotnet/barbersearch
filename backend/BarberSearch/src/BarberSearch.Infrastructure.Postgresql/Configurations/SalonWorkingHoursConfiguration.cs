using BarberSearch.Domain.Salons;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BarberSearch.Infrastructure.Postgresql.Configurations;

/// <summary>
/// Конфигурация таблицы <c>salon_working_hours</c> — недельных часов работы салона
/// (дочерняя сущность агрегата <c>Salon</c>).
/// </summary>
/// <remarks>
/// Семь строк по дням недели задают рамку для графика мастера; ноль строк — «не задано».
/// Другое количество строк — повреждённые данные, их читают как «не задано».
/// </remarks>
public class SalonWorkingHoursConfiguration : IEntityTypeConfiguration<SalonWorkingHours>
{
    public void Configure(EntityTypeBuilder<SalonWorkingHours> builder)
    {
        builder.ToTable("salon_working_hours", table =>
        {
            table.HasCheckConstraint(
                "ck_salon_working_hours_day_of_week",
                CheckConstraintSql.EnumIn<DayOfWeek>("day_of_week"));

            // В выходной время не задаётся, в рабочий день конец обязан быть позже начала.
            table.HasCheckConstraint(
                "ck_salon_working_hours_time_range",
                "is_day_off OR end_time > start_time");
        });

        builder.HasKey(x => x.Id).HasName("pk_salon_working_hours");

        // xmin и на дочерней строке: UPDATE ребёнка не трогает корень агрегата (R-05).
        builder.UseXminConcurrencyToken();

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        builder.Property(x => x.SalonId).HasColumnName("salon_id");
        builder.Property(x => x.DayOfWeek).HasColumnName("day_of_week").HasConversion<string>();
        builder.Property(x => x.StartTime).HasColumnName("start_time");
        builder.Property(x => x.EndTime).HasColumnName("end_time");
        builder.Property(x => x.IsDayOff).HasColumnName("is_day_off");

        // Часы принадлежат салону: удаление агрегата удаляет и рамку.
        builder.HasOne(x => x.Salon)
            .WithMany(salon => salon.WorkingHours)
            .HasForeignKey(x => x.SalonId)
            .HasConstraintName("fk_salon_working_hours_salon_id")
            .OnDelete(DeleteBehavior.Cascade);

        // На один день недели у салона — одна запись.
        builder.HasIndex(x => new { x.SalonId, x.DayOfWeek })
            .IsUnique()
            .HasDatabaseName("ux_salon_working_hours_salon_id_day_of_week");
    }
}
