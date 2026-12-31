using BarberSearch.Domain;
using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.BarberProfiles.ValueObjects;
using BarberSearch.Domain.Common.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BarberSearch.Infrastructure.Postgresql.Configurations;

/// <summary>
/// Конфигурация таблицы <c>barber_profiles</c> — агрегатного корня профиля барбера.
/// </summary>
/// <remarks>
/// Объекты-значения <see cref="DisplayName"/> и <see cref="YearsOfExperience"/> — owned-типы
/// в этой же таблице: отдельного смысла вне профиля они не имеют.
/// Дочерние коллекции (салоны, услуги, специализации, портфолио, отпуска) настраиваются
/// из конфигураций самих дочерних сущностей.
/// </remarks>
public class BarberProfileConfiguration : IEntityTypeConfiguration<BarberProfile>
{
    public void Configure(EntityTypeBuilder<BarberProfile> builder)
    {
        builder.ToTable("barber_profiles", table =>
        {
            table.HasCheckConstraint(
                "ck_barber_profiles_display_name",
                FormattableString.Invariant(
                    $"char_length(display_name) BETWEEN 1 AND {DisplayName.MAX_LENGTH}"));
            table.HasCheckConstraint(
                "ck_barber_profiles_years_of_experience",
                FormattableString.Invariant(
                    $"years_of_experience BETWEEN {Constants.MIN_YEARS_OF_EXPERIENCE} AND {Constants.MAX_YEARS_OF_EXPERIENCE}"));
            table.HasCheckConstraint(
                "ck_barber_profiles_grade",
                CheckConstraintSql.EnumIn<Grade>("grade"));

            // null-рейтинг и нулевой счётчик отзывов — одно и то же состояние («отзывов нет»),
            // поэтому они меняются только вместе.
            table.HasCheckConstraint(
                "ck_barber_profiles_rating",
                "(rating IS NULL) = (reviews_count = 0) " +
                "AND (rating IS NULL OR " +
                CheckConstraintSql.DecimalRange("rating", Constants.MIN_RATING, Constants.MAX_RATING) +
                ")");
            table.HasCheckConstraint(
                "ck_barber_profiles_reviews_count",
                "reviews_count >= 0");
            // Буфер между клиентами — операционная настройка профиля: 0 = перерыва нет.
            table.HasCheckConstraint(
                "ck_barber_profiles_buffer_minutes",
                FormattableString.Invariant(
                    $"buffer_minutes BETWEEN {Constants.MIN_BUFFER_MINUTES} AND {Constants.MAX_BUFFER_MINUTES}"));

            // Имя Telegram в каноническом виде: без ведущего «@» и только нижний регистр.
            // Длина и алфавит повторяют правила домена, чтобы обход агрегата не записал в
            // таблицу значение, которое домен потом не сможет прочитать и сравнить.
            table.HasCheckConstraint(
                "ck_barber_profiles_telegram_username",
                FormattableString.Invariant(
                    $"telegram_username IS NULL OR (char_length(telegram_username) BETWEEN {Constants.MIN_TELEGRAM_USERNAME_LENGTH} AND {Constants.MAX_TELEGRAM_USERNAME_LENGTH} AND telegram_username ~ '^[a-z0-9_]+$')"));
            // Подтверждённым может быть только заданное имя: флаг без имени — противоречие.
            table.HasCheckConstraint(
                "ck_barber_profiles_telegram_username_verified",
                "NOT is_telegram_username_verified OR telegram_username IS NOT NULL");
            // Хеш кода и срок ожидания появляются и исчезают только вместе.
            table.HasCheckConstraint(
                "ck_barber_profiles_telegram_verification_code",
                "(telegram_verification_code_hash IS NULL) = (telegram_verification_expires_at IS NULL)");
            // Хеш — SHA-256 в нижнем регистре: 64 hex-символа. Проверка не даёт записать
            // в колонку ожидающего кода строку, которую домен не примет.
            table.HasCheckConstraint(
                "ck_barber_profiles_telegram_verification_code_hash",
                FormattableString.Invariant(
                    $"telegram_verification_code_hash IS NULL OR telegram_verification_code_hash ~ '^[0-9a-f]{{{Constants.MAX_TOKEN_HASH_LENGTH}}}$'"));

            // Имя MAX в каноническом виде: без ведущего «@» и только нижний регистр.
            // Длина и алфавит повторяют правила домена, чтобы обход агрегата не записал в
            // таблицу значение, которое домен потом не сможет прочитать и сравнить.
            table.HasCheckConstraint(
                "ck_barber_profiles_max_username",
                FormattableString.Invariant(
                    $"max_username IS NULL OR (char_length(max_username) BETWEEN {Constants.MIN_MAX_USERNAME_LENGTH} AND {Constants.MAX_MAX_USERNAME_LENGTH} AND max_username ~ '^[a-z0-9_]+$')"));
        });

        builder.HasKey(x => x.Id).HasName("pk_barber_profiles");

        // Оптимистическая блокировка: конкурентный UPDATE не перезаписывает чужую правку (R-05).
        builder.UseXminConcurrencyToken();

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        builder.Property(x => x.UserId).HasColumnName("user_id");
        builder.Property(x => x.Grade).HasColumnName("grade").HasConversion<string>();
        builder.Property(x => x.Bio)
            .HasColumnName("bio")
            .HasMaxLength(Constants.MAX_TEXT_LENGTH);
        builder.Property(x => x.Rating).HasColumnName("rating")
            .HasPrecision(ColumnPrecision.RATING_PRECISION, ColumnPrecision.RATING_SCALE);
        builder.Property(x => x.ReviewsCount).HasColumnName("reviews_count");
        builder.Property(x => x.LatePolicy)
            .HasColumnName("late_policy")
            .HasMaxLength(Constants.MAX_LATE_POLICY_LENGTH)
            .IsRequired();

        // Перерыв между клиентами: default 0 — у существующих профилей прежнее поведение.
        // Значение не входит в длительность визита и в Booking.EndAt, поэтому в броне
        // не снимается snapshot'ом.
        builder.Property(x => x.BufferMinutes)
            .HasColumnName("buffer_minutes")
            .HasDefaultValue(0)
            .IsRequired();

        builder.Property(x => x.IsActive).HasColumnName("is_active");
        builder.Property(x => x.IsVerified).HasColumnName("is_verified");

        builder.OwnsOne(x => x.DisplayName, displayName =>
            displayName.Property(value => value.Value)
                .HasColumnName("display_name")
                .HasMaxLength(DisplayName.MAX_LENGTH)
                .IsRequired());

        builder.OwnsOne(x => x.YearsOfExperience, experience =>
            experience.Property(value => value.Value)
                .HasColumnName("years_of_experience")
                .IsRequired());

        // Рабочий телефон мастера — owned-тип PhoneNumber в этой же таблице, как у User
        // и Salon: каноническое значение лежит в phone_number. Колонка nullable: профили,
        // созданные до появления поля, не должны ронять чтение, а новый профиль без номера
        // не создаётся на уровне Application.
        builder.OwnsOne(x => x.PhoneNumber, phone =>
        {
            phone.Property(number => number.Value)
                .HasColumnName("phone_number")
                .HasMaxLength(PhoneNumber.MAX_INPUT_LENGTH)
                .IsRequired(false);
        });

        // Имя Telegram — такой же необязательный owned-тип, как рабочий телефон выше:
        // профиль без имени хранит telegram_username IS NULL. Канонический вид (без «@»
        // и в нижнем регистре) обеспечивает объект-значение TelegramUsername.
        builder.OwnsOne(x => x.TelegramUsername, telegramUsername =>
        {
            telegramUsername.Property(username => username.Value)
                .HasColumnName("telegram_username")
                .HasMaxLength(Constants.MAX_TELEGRAM_USERNAME_LENGTH)
                .IsRequired(false);
        });

        // Имя MAX — такой же необязательный owned-тип, как имя Telegram выше: профиль без
        // имени хранит max_username IS NULL. Канонический вид (без «@» и в нижнем регистре)
        // обеспечивает объект-значение MaxUsername. Подтверждения владения у имени MAX нет,
        // поэтому ни флага, ни колонок кода здесь нет.
        builder.OwnsOne(x => x.MaxUsername, maxUsername =>
        {
            maxUsername.Property(username => username.Value)
                .HasColumnName("max_username")
                .HasMaxLength(Constants.MAX_MAX_USERNAME_LENGTH)
                .IsRequired(false);
        });

        // Подтверждение имени Telegram: флаг NOT NULL с DEFAULT false — миграция
        // AddTelegramUsername. У существующих профилей имени нет, подтверждать нечего.
        builder.Property(x => x.IsTelegramUsernameVerified)
            .HasColumnName("is_telegram_username_verified")
            .IsRequired()
            .HasDefaultValue(false);

        // Ожидающий проверки код: в базе только SHA-256 и срок, открытый код не хранится.
        // Пара колонок nullable и меняется только вместе (check выше). Секрет не входит
        // в проекции ответов и в allowlist аудита.
        builder.Property(x => x.TelegramVerificationCodeHash)
            .HasColumnName("telegram_verification_code_hash")
            .HasMaxLength(Constants.MAX_TOKEN_HASH_LENGTH);
        builder.Property(x => x.TelegramVerificationExpiresAt)
            .HasColumnName("telegram_verification_expires_at");

        // Списки строк и перечислений хранятся массивами Postgres: это компактно и
        // не требует отдельных таблиц, а фильтровать их позволяет GIN-индекс ниже.
        builder.PrimitiveCollection(x => x.Languages)
            .HasColumnName("languages")
            .IsRequired()
            .ElementType().HasConversion<string>();

        builder.PrimitiveCollection(x => x.PaymentMethods)
            .HasColumnName("payment_methods")
            .IsRequired()
            .ElementType().HasConversion<string>();

        builder.Property(x => x.CertificatesAndTraining)
            .HasColumnName("certificates_and_training")
            .IsRequired();

        builder.Property(x => x.Achievements)
            .HasColumnName("achievements")
            .IsRequired();

        builder.Property(x => x.CommunicationFormat)
            .HasColumnName("communication_format")
            .IsRequired();

        builder.Property(x => x.Goodies)
            .HasColumnName("goodies")
            .IsRequired();

        // Дополнительные услуги — тот же text[], что и остальные строковые списки профиля.
        // GIN-индекса по массиву нет намеренно: фильтр витрины ищет подстроку через
        // `EXISTS (SELECT 1 FROM unnest(...) WHERE value ILIKE ...)`, а array GIN ускоряет
        // только точное совпадение и в этом плане не участвует (backend/AGENT.md §15.2).
        builder.Property(x => x.AdditionalServices)
            .HasColumnName("additional_services")
            .IsRequired();

        // У пользователя не может быть двух профилей барбера.
        builder.HasIndex(x => x.UserId)
            .IsUnique()
            .HasDatabaseName("ux_barber_profiles_user_id");

        // Поиск ожидающего подтверждения по хешу кода. Частичный: профили без ожидающего
        // кода в индекс не попадают. Уникальность — та же защита, что у хешей одноразовых
        // токенов: коллизия CSPRNG не должна молча связать один код с двумя профилями.
        builder.HasIndex(x => x.TelegramVerificationCodeHash)
            .IsUnique()
            .HasFilter("telegram_verification_code_hash IS NOT NULL")
            .HasDatabaseName("ux_barber_profiles_telegram_verification_code_hash");

        // Индекс порядка выдачи поиска сознательно не объявлен в EF-модели: ORDER BY
        // (rating IS NULL), rating DESC, id требует expression-индекса, а HasIndex его
        // не выражает. Единственный поисковый индекс — ix_barber_profiles_search_keyset
        // (raw SQL в AddSearchKeysetIndex); прежние ix_barber_profiles_search
        // (rating DESC NULLS LAST, id) и ix_barber_profiles_is_active_is_verified_rating
        // (is_active, is_verified, rating DESC) удалены как неиспользуемые (R-38).

        // Поиск «барберы, говорящие на языке» идёт оператором @> по массиву.
        builder.HasIndex(x => x.Languages)
            .HasMethod("gin")
            .HasDatabaseName("ix_barber_profiles_languages");
    }
}
