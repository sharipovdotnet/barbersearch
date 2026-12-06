using BarberSearch.Domain;
using BarberSearch.Domain.Common.ValueObjects;
using BarberSearch.Domain.Salons;
using BarberSearch.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BarberSearch.Infrastructure.Postgresql.Configurations;

/// <summary>
/// Конфигурация таблицы <c>salons</c> — агрегатного корня салона.
/// </summary>
public class SalonConfiguration : IEntityTypeConfiguration<Salon>
{
    public void Configure(EntityTypeBuilder<Salon> builder)
    {
        builder.ToTable("salons", table =>
        {
            table.HasCheckConstraint(
                "ck_salons_name",
                "char_length(btrim(name)) > 0");
            table.HasCheckConstraint(
                "ck_salons_address",
                "char_length(btrim(address)) > 0");
            table.HasCheckConstraint(
                "ck_salons_city",
                "char_length(btrim(city)) > 0");
            table.HasCheckConstraint(
                "ck_salons_country",
                "char_length(btrim(country)) > 0");
            table.HasCheckConstraint(
                "ck_salons_time_zone_id",
                "char_length(btrim(time_zone_id)) > 0");
            table.HasCheckConstraint(
                "ck_salons_latitude",
                FormattableString.Invariant(
                    $"latitude BETWEEN {Constants.MIN_LATITUDE} AND {Constants.MAX_LATITUDE}"));
            table.HasCheckConstraint(
                "ck_salons_longitude",
                FormattableString.Invariant(
                    $"longitude BETWEEN {Constants.MIN_LONGITUDE} AND {Constants.MAX_LONGITUDE}"));
            // Модерация: те же правила, что у заявки в барберы, — причина отказа не пустая
            // и не длиннее 500 символов, статус — одно из трёх значений.
            table.HasCheckConstraint(
                "ck_salons_moderation_status",
                CheckConstraintSql.EnumIn<SalonModerationStatus>("moderation_status"));
            table.HasCheckConstraint(
                "ck_salons_rejection_reason",
                FormattableString.Invariant(
                    $"rejection_reason IS NULL OR char_length(rejection_reason) BETWEEN 1 AND {Constants.MAX_SALON_REJECTION_REASON_LENGTH}"));
            // Тип места: известные значения перечисления и правило видимости. Скрытым
            // (is_listed = false) может быть только кабинет, дом и выезд: барбершоп и студия
            // аренды кресел существуют, чтобы быть в каталоге. Ограничение — последняя линия
            // защиты: те же правила проверяет домен (salon.kind.unknown / salon.isListed.kind).
            table.HasCheckConstraint(
                "ck_salons_kind",
                CheckConstraintSql.EnumIn<PlaceKind>("kind"));
            // Торговый формат: известные значения перечисления. Это классификация заведения
            // (барбершоп, парикмахерская, студия колористики, салон красоты), а не вид места —
            // те же правила проверяет домен (salon.type.unknown), это последняя линия защиты.
            table.HasCheckConstraint(
                "ck_salons_type",
                CheckConstraintSql.EnumIn<SalonType>("type"));
            table.HasCheckConstraint(
                "ck_salons_listed_kind",
                "NOT is_listed OR "
                + CheckConstraintSql.EnumIn<PlaceKind>(
                    "kind",
                    PlaceKind.Salon,
                    PlaceKind.RentalStudio,
                    PlaceKind.SoloStudio));
        });

        builder.HasKey(x => x.Id).HasName("pk_salons");

        // Оптимистическая блокировка: конкурентный UPDATE не перезаписывает чужую правку (R-05).
        builder.UseXminConcurrencyToken();

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        builder.Property(x => x.Name)
            .HasColumnName("name")
            .HasMaxLength(Constants.MAX_SALON_NAME_LENGTH)
            .IsRequired();
        builder.Property(x => x.Address)
            .HasColumnName("address")
            .HasMaxLength(Constants.MAX_SALON_ADDRESS_LENGTH)
            .IsRequired();
        builder.Property(x => x.City)
            .HasColumnName("city")
            .HasMaxLength(Constants.MAX_SALON_CITY_LENGTH)
            .IsRequired();
        builder.Property(x => x.PostalCode)
            .HasColumnName("postal_code")
            .HasMaxLength(Constants.MAX_SALON_POSTAL_CODE_LENGTH);
        builder.Property(x => x.Country)
            .HasColumnName("country")
            .HasMaxLength(Constants.MAX_SALON_COUNTRY_LENGTH)
            .IsRequired();

        // Идентификатор часового пояса IANA, например Europe/Moscow. Разрешимость
        // проверяет домен при записи (Salon.Create / UpdateLocation, R-01).
        builder.Property(x => x.TimeZoneId)
            .HasColumnName("time_zone_id")
            .HasMaxLength(Constants.MAX_TIME_ZONE_ID_LENGTH)
            .IsRequired();

        builder.Property(x => x.Latitude).HasColumnName("latitude");
        builder.Property(x => x.Longitude).HasColumnName("longitude");
        // Телефон — объект-значение PhoneNumber, колонка остаётся nullable text: конвертер
        // хранит PhoneNumber.Value, как у Email. Owned-тип здесь не подходит: EF теряет
        // снимок owned-значения при замене инстанса доменом, а телефон салона обязан попадать
        // в журнал аудита. Свободные записи, сделанные до появления проверки, читаются через
        // PhoneNumber.FromStorage и чтение не роняют.
        builder.Property(x => x.PhoneNumber)
            .HasColumnName("phone_number")
            .HasMaxLength(PhoneNumber.MAX_INPUT_LENGTH)
            .HasConversion(
                phone => phone!.Value,
                value => PhoneNumber.FromStorage(value))
            .IsRequired(false);
        builder.Property(x => x.WebsiteUrl)
            .HasColumnName("website_url")
            .HasMaxLength(Constants.MAX_URL_LENGTH);
        builder.Property(x => x.IsActive).HasColumnName("is_active");

        // Тип места хранится именем (Salon/RentalStudio/...), чтобы значение читалось в
        // таблице без справочника. Default Salon и true описывают все существующие и
        // админские строки — backfill не нужен.
        builder.Property(x => x.Kind)
            .HasColumnName("kind")
            .HasConversion<string>()
            .HasDefaultValue(PlaceKind.Salon);
        // Торговый формат — имя enum с default Barbershop: все исторические и админские
        // салоны платформы заведены как барбершопы, поэтому backfill не нужен. Значение
        // задаётся только при создании, как и вид места.
        builder.Property(x => x.Type)
            .HasColumnName("type")
            .HasConversion<string>()
            .HasDefaultValue(SalonType.Barbershop);
        builder.Property(x => x.IsListed)
            .HasColumnName("is_listed")
            .HasDefaultValue(true);

        // Владелец — связь, а не роль: у админского салона owner_user_id = NULL.
        // Удаление аккаунта владельца не удаляет салон, а обнуляет владельца.
        builder.Property(x => x.OwnerUserId).HasColumnName("owner_user_id");
        builder.Property(x => x.ModerationStatus)
            .HasColumnName("moderation_status")
            .HasConversion<string>()
            .HasDefaultValue(SalonModerationStatus.Active);
        builder.Property(x => x.RejectionReason)
            .HasColumnName("rejection_reason")
            .HasMaxLength(Constants.MAX_SALON_REJECTION_REASON_LENGTH);
        builder.Property(x => x.ReviewedAt).HasColumnName("reviewed_at");
        builder.Property(x => x.ReviewedByUserId).HasColumnName("reviewed_by_user_id");

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.OwnerUserId)
            .HasConstraintName("fk_salons_users_owner_user_id")
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.ReviewedByUserId)
            .HasConstraintName("fk_salons_users_reviewed_by_user_id")
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.City, x.IsActive })
            .HasDatabaseName("ix_salons_city_is_active");

        // Индексы под FK: удаление аккаунта владельца/администратора проверяет ссылки.
        builder.HasIndex(x => x.OwnerUserId)
            .HasDatabaseName("ix_salons_owner_user_id");
        builder.HasIndex(x => x.ReviewedByUserId)
            .HasDatabaseName("ix_salons_reviewed_by_user_id");
    }
}
