using BarberSearch.Domain;
using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Common.ValueObjects;
using BarberSearch.Domain.Users;
using BarberSearch.Domain.Users.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BarberSearch.Infrastructure.Postgresql.Configurations;

/// <summary>
/// Конфигурация таблицы <c>users</c> — агрегатного корня пользователя.
/// </summary>
public class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users", table =>
        {
            // Длина ограничена на уровне БД, а не только доменом: иначе адрес длиннее
            // предела btree-индекса ронял вставку в 500 (R-03). citext, в свою очередь,
            // делает уникальность и сравнение email регистронезависимыми.
            table.HasCheckConstraint(
                "ck_users_email",
                $"char_length(email) BETWEEN {Constants.MIN_EMAIL_LENGTH} AND {Constants.MAX_EMAIL_LENGTH}");
            table.HasCheckConstraint(
                "ck_users_role",
                CheckConstraintSql.EnumIn<UserRole>("role"));
            table.HasCheckConstraint(
                "ck_users_security_stamp",
                "char_length(security_stamp) > 0");
            // Счётчик неудачных входов (R-21) не может быть отрицательным; верхнюю границу
            // держит домен, а не БД: там же считается задержка блокировки.
            table.HasCheckConstraint(
                "ck_users_failed_login_attempts",
                "failed_login_attempts >= 0");
            // Согласие (#42): редакция и время появляются вместе либо остаются NULL у обоих.
            // Старые и админ-созданные аккаунты — второй случай, и backfill для них
            // невозможен: согласие, которого не было, доказать нельзя.
            table.HasCheckConstraint(
                "ck_users_consent",
                "(consent_policy_version IS NULL) = (consented_at IS NULL) " +
                "AND (consent_policy_version IS NULL OR char_length(consent_policy_version) > 0)");

            // Премодерация аватара: статус — одно из трёх значений, причина отказа не пустая
            // и не длиннее 500 символов. Те же правила проверяет домен, ограничение —
            // последняя линия защиты.
            table.HasCheckConstraint(
                "ck_users_avatar_moderation_status",
                CheckConstraintSql.EnumIn<PhotoModerationStatus>("avatar_moderation_status"));
            table.HasCheckConstraint(
                "ck_users_avatar_rejection_reason",
                FormattableString.Invariant(
                    $"avatar_rejection_reason IS NULL OR char_length(avatar_rejection_reason) BETWEEN 1 AND {Constants.MAX_PHOTO_REJECTION_REASON_LENGTH}"));

            // Имя Telegram в каноническом виде: без ведущего «@» и только нижний регистр.
            // Длина и алфавит повторяют правила домена, чтобы обход агрегата не записал в
            // таблицу значение, которое домен потом не сможет прочитать и сравнить.
            table.HasCheckConstraint(
                "ck_users_telegram_username",
                FormattableString.Invariant(
                    $"telegram_username IS NULL OR (char_length(telegram_username) BETWEEN {Constants.MIN_TELEGRAM_USERNAME_LENGTH} AND {Constants.MAX_TELEGRAM_USERNAME_LENGTH} AND telegram_username ~ '^[a-z0-9_]+$')"));
            // Подтверждённым может быть только заданное имя: флаг без имени — противоречие.
            table.HasCheckConstraint(
                "ck_users_telegram_username_verified",
                "NOT is_telegram_username_verified OR telegram_username IS NOT NULL");
            // Хеш кода и срок ожидания появляются и исчезают только вместе.
            table.HasCheckConstraint(
                "ck_users_telegram_verification_code",
                "(telegram_verification_code_hash IS NULL) = (telegram_verification_expires_at IS NULL)");
            // Хеш — SHA-256 в нижнем регистре: 64 hex-символа. Проверка не даёт записать
            // в колонку ожидающего кода строку, которую домен не примет.
            table.HasCheckConstraint(
                "ck_users_telegram_verification_code_hash",
                FormattableString.Invariant(
                    $"telegram_verification_code_hash IS NULL OR telegram_verification_code_hash ~ '^[0-9a-f]{{{Constants.MAX_TOKEN_HASH_LENGTH}}}$'"));

            // Имя MAX в каноническом виде: без ведущего «@» и только нижний регистр.
            // Длина и алфавит повторяют правила домена, чтобы обход агрегата не записал в
            // таблицу значение, которое домен потом не сможет прочитать и сравнить.
            table.HasCheckConstraint(
                "ck_users_max_username",
                FormattableString.Invariant(
                    $"max_username IS NULL OR (char_length(max_username) BETWEEN {Constants.MIN_MAX_USERNAME_LENGTH} AND {Constants.MAX_MAX_USERNAME_LENGTH} AND max_username ~ '^[a-z0-9_]+$')"));
        });

        builder.HasKey(x => x.Id).HasName("pk_users");

        // Оптимистическая блокировка: конкурентный UPDATE не перезаписывает чужую правку (R-05).
        builder.UseXminConcurrencyToken();

        // UUIDv7 генерирует домен (Entity..ctor) — база значение не подставляет.
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        // citext хранит канонический адрес (домен приводит регистр), а сравнение и
        // уникальный индекс делает регистронезависимыми сама БД. Адрес — объект-значение
        // Email, но колонка остаётся строковой: конвертер хранит Email.Value. Owned-тип
        // здесь не подходит по двум причинам. Первая: EF теряет снимок owned-значения,
        // когда домен заменяет инстанс (та же дыра, что у BarberProfile.DisplayName, D4),
        // а адрес обязан попадать в журнал аудита — и при создании, и в diff смены.
        // Вторая: owned-навигация в запросах требует постоянного .Value, а строковая
        // колонка сохраняет прежние сравнения по citext. HasMaxLength фиксирует контракт
        // в модели, но DDL для citext длину не задаёт (у типа нет модификатора),
        // поэтому фактически длину ограничивает check-ограничение.
        builder.Property(x => x.Email)
            .HasColumnName("email")
            .HasColumnType("citext")
            .HasMaxLength(Constants.MAX_EMAIL_LENGTH)
            .IsRequired()
            .HasConversion(
                email => email.Value,
                value => Email.FromStorage(value));
        builder.Property(x => x.PasswordHash)
            .HasColumnName("password_hash")
            .HasMaxLength(Constants.MAX_PASSWORD_HASH_LENGTH)
            .IsRequired();
        builder.Property(x => x.FirstName)
            .HasColumnName("first_name")
            .HasMaxLength(Constants.MAX_USER_FIRST_NAME_LENGTH)
            .IsRequired();
        builder.Property(x => x.LastName)
            .HasColumnName("last_name")
            .HasMaxLength(Constants.MAX_USER_LAST_NAME_LENGTH)
            .IsRequired();
        // Телефон — owned-тип PhoneNumber в этой же таблице: отдельной сущности у номера
        // нет. Навигация необязательна: аккаунт без телефона хранит phone_number IS NULL.
        // Колонка остаётся nullable text: в базе могли сохраниться свободные записи,
        // сделанные до появления валидации, и миграция не должна их ронять.
        builder.OwnsOne(x => x.PhoneNumber, phone =>
        {
            phone.Property(number => number.Value)
                .HasColumnName("phone_number")
                .HasMaxLength(PhoneNumber.MAX_INPUT_LENGTH)
                .IsRequired(false);
        });
        // Имя Telegram — такой же необязательный owned-тип: аккаунт без имени хранит
        // telegram_username IS NULL. Значение в колонке уже каноническое (без «@» и в
        // нижнем регистре), это обеспечивает объект-значение TelegramUsername.
        builder.OwnsOne(x => x.TelegramUsername, telegramUsername =>
        {
            telegramUsername.Property(username => username.Value)
                .HasColumnName("telegram_username")
                .HasMaxLength(Constants.MAX_TELEGRAM_USERNAME_LENGTH)
                .IsRequired(false);
        });
        // Имя MAX — такой же необязательный owned-тип: аккаунт без имени хранит
        // max_username IS NULL. Значение в колонке уже каноническое (без «@» и в нижнем
        // регистре), это обеспечивает объект-значение MaxUsername. Подтверждения владения
        // у имени MAX нет, поэтому ни флага, ни колонок кода здесь нет.
        builder.OwnsOne(x => x.MaxUsername, maxUsername =>
        {
            maxUsername.Property(username => username.Value)
                .HasColumnName("max_username")
                .HasMaxLength(Constants.MAX_MAX_USERNAME_LENGTH)
                .IsRequired(false);
        });
        builder.Property(x => x.AvatarUrl)
            .HasColumnName("avatar_url")
            .HasMaxLength(Constants.MAX_URL_LENGTH);

        // Подтверждение имени Telegram: флаг NOT NULL с DEFAULT false — миграция
        // AddTelegramUsername. У существующих аккаунтов имени нет, подтверждать нечего.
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

        // Административная блокировка аватара: NOT NULL с DEFAULT false — миграция
        // AddUserAvatarBlocked. Существующие строки получают false, то есть фото видимо.
        builder.Property(x => x.IsAvatarBlocked)
            .HasColumnName("is_avatar_blocked")
            .IsRequired()
            .HasDefaultValue(false);

        // Премодерация аватара: enum хранится именем (Pending/Approved/Rejected), чтобы
        // значение читалось в таблице без справочника. Default Approved описывает все
        // существующие строки и аккаунты без аватара: миграция AddPhotoModeration не
        // перепроверяет старые кадры.
        builder.Property(x => x.AvatarModerationStatus)
            .HasColumnName("avatar_moderation_status")
            .HasConversion<string>()
            .HasDefaultValue(PhotoModerationStatus.Approved);
        builder.Property(x => x.AvatarSubmittedAt).HasColumnName("avatar_submitted_at");
        builder.Property(x => x.AvatarReviewedAt).HasColumnName("avatar_reviewed_at");
        builder.Property(x => x.AvatarReviewedByUserId).HasColumnName("avatar_reviewed_by_user_id");
        builder.Property(x => x.AvatarRejectionReason)
            .HasColumnName("avatar_rejection_reason")
            .HasMaxLength(Constants.MAX_PHOTO_REJECTION_REASON_LENGTH);

        builder.Property(x => x.IsEmailVerified).HasColumnName("is_email_verified");

        // Срок обязательного подтверждения email: nullable timestamptz. У подтверждённых
        // аккаунтов и у созданных до среза значение NULL; миграция AddEmailVerificationDeadline
        // проставляет неподтверждённым строкам запас в 3 дня от момента миграции. Индекса нет:
        // срок читается по первичному ключу в проверке security stamp, а не сканируется запросом.
        builder.Property(x => x.EmailVerificationDeadline)
            .HasColumnName("email_verification_deadline");

        builder.Property(x => x.IsPhoneVerified).HasColumnName("is_phone_verified");
        builder.Property(x => x.Role).HasColumnName("role").HasConversion<string>();
        builder.Property(x => x.IsActive).HasColumnName("is_active");
        builder.Property(x => x.LastLoginAt).HasColumnName("last_login_at");

        // Защита входа от перебора (R-21): счётчик неудач, момент последней неудачи и конец
        // блокировки. Значения считает домен, база только хранит их.
        builder.Property(x => x.FailedLoginAttempts)
            .HasColumnName("failed_login_attempts")
            .IsRequired();
        builder.Property(x => x.LastFailedLoginAt).HasColumnName("last_failed_login_at");
        builder.Property(x => x.LockoutEnd).HasColumnName("lockout_end");

        // Отпечаток учётных данных: сверяется с claim'ом security_stamp на каждом запросе.
        builder.Property(x => x.SecurityStamp)
            .HasColumnName("security_stamp")
            .HasMaxLength(Constants.MAX_SECURITY_STAMP_LENGTH)
            .IsRequired();

        // Это граница другого агрегата: навигации на BarberProfile нет, только идентификатор.
        builder.Property(x => x.BarberProfileId).HasColumnName("barber_profile_id");

        // Подтверждаемое согласие (#42): редакция Политики, серверное время и IP.
        // IP — персональные данные: колонка существует только здесь и никуда дальше не
        // проецируется (ни в API, ни в audit_log, ни в логи).
        builder.Property(x => x.ConsentPolicyVersion)
            .HasColumnName("consent_policy_version")
            .HasColumnType("text")
            .HasMaxLength(UserConsent.MAX_POLICY_VERSION_LENGTH);
        builder.Property(x => x.ConsentedAt).HasColumnName("consented_at");
        builder.Property(x => x.ConsentIp)
            .HasColumnName("consent_ip")
            .HasColumnType("inet");

        // FK без навигации: привязка пользователя к профилю не может ссылаться на
        // несуществующий профиль (LinkUserBarberProfileHandler полагается на БД).
        builder.HasOne<BarberProfile>()
            .WithMany()
            .HasForeignKey(x => x.BarberProfileId)
            .HasConstraintName("fk_users_barber_profiles_barber_profile_id")
            .OnDelete(DeleteBehavior.Restrict);

        // Кто проверил аватар: удаление аккаунта администратора обнуляет автора решения,
        // а не удаляет пользователя.
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.AvatarReviewedByUserId)
            .HasConstraintName("fk_users_users_avatar_reviewed_by_user_id")
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => x.Email)
            .IsUnique()
            .HasDatabaseName("ux_users_email");

        // Поиск ожидающего подтверждения по хешу кода. Частичный: аккаунты без ожидающего
        // кода (их большинство) в индекс не попадают.
        // Уникальность — та же защита, что у хешей одноразовых токенов: коллизия CSPRNG
        // не должна молча связать один код с двумя аккаунтами.
        builder.HasIndex(x => x.TelegramVerificationCodeHash)
            .IsUnique()
            .HasFilter("telegram_verification_code_hash IS NOT NULL")
            .HasDatabaseName("ux_users_telegram_verification_code_hash");

        builder.HasIndex(x => x.BarberProfileId)
            .HasDatabaseName("ix_users_barber_profile_id");

        // Очередь модерации аватаров: только Pending, FIFO по avatar_submitted_at, id —
        // хвост курсора. Частичный индекс: аккаунты без аватара в очередь не попадают.
        builder.HasIndex(x => new { x.AvatarModerationStatus, x.AvatarSubmittedAt, x.Id })
            .HasDatabaseName("ix_users_avatar_moderation_status_submitted_at")
            .HasFilter("avatar_url IS NOT NULL");

        // Индекс под FK: удаление аккаунта администратора проверяет ссылки.
        builder.HasIndex(x => x.AvatarReviewedByUserId)
            .HasDatabaseName("ix_users_avatar_reviewed_by_user_id");
    }
}
