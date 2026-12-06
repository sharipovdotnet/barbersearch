using BarberSearch.Domain;
using BarberSearch.Domain.HairServices;
using BarberSearch.Domain.Specializations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BarberSearch.Infrastructure.Postgresql.Configurations;

/// <summary>
/// Конфигурация таблицы <c>specializations</c> — справочника специализаций.
/// </summary>
/// <remarks>
/// Категория обязательна: категория услуги каталога вычисляется из категории её
/// специализации, поэтому у услуги своего поля категории нет.
/// </remarks>
public class SpecializationConfiguration : IEntityTypeConfiguration<Specialization>
{
    public void Configure(EntityTypeBuilder<Specialization> builder)
    {
        builder.ToTable("specializations", table =>
        {
            table.HasCheckConstraint(
                "ck_specializations_name",
                "char_length(btrim(name)) > 0");
            table.HasCheckConstraint(
                "ck_specializations_name_length",
                FormattableString.Invariant(
                    $"char_length(name) <= {Constants.MAX_SPECIALIZATION_NAME_LENGTH}"));
            table.HasCheckConstraint(
                "ck_specializations_category",
                CheckConstraintSql.EnumIn<ServiceCategory>("category"));
        });

        builder.HasKey(x => x.Id).HasName("pk_specializations");

        // Оптимистическая блокировка: конкурентный UPDATE не перезаписывает чужую правку (R-05).
        builder.UseXminConcurrencyToken();

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        // citext: сравнение без учёта регистра делает сама БД, поэтому обычный уникальный
        // индекс ниже запрещает и «Стрижка», и «стрижка» (решение владельца, AGENT.md §12).
        // HasMaxLength фиксирует предел в модели, но у citext нет модификатора длины, поэтому
        // фактическую длину держит check-ограничение ck_specializations_name_length ниже.
        builder.Property(x => x.Name)
            .HasColumnName("name")
            .HasColumnType("citext")
            .HasMaxLength(Constants.MAX_SPECIALIZATION_NAME_LENGTH)
            .IsRequired();
        builder.Property(x => x.Description)
            .HasColumnName("description")
            .HasMaxLength(Constants.MAX_TEXT_LENGTH);

        // Категория хранится именем, как и остальные enum'ы домена; список значений
        // в check-ограничении строится из перечисления, без магических чисел.
        builder.Property(x => x.Category).HasColumnName("category").HasConversion<string>();

        builder.Property(x => x.IsActive).HasColumnName("is_active");

        // Имя занимает и неактивная запись: иначе после её активации в справочнике
        // оказались бы два одинаковых тега, и фильтр клиента разошёлся бы на два.
        builder.HasIndex(x => x.Name)
            .HasDatabaseName("ux_specializations_name")
            .IsUnique();
    }
}
