using BarberSearch.Domain;
using BarberSearch.Domain.QuickSignIn;
using BarberSearch.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BarberSearch.Infrastructure.Postgresql.Configurations;

/// <summary>
/// Конфигурация таблицы <c>quick_sign_in_devices</c> — привязок устройств для входа по коду.
/// </summary>
/// <remarks>
/// <para>
/// Таблица хранит только привязку: хеш ключа устройства, хеш кода вместе с серверным перцем
/// и счётчик неудачных попыток. Пары access/refresh здесь нет и быть не должно — иначе отзыв
/// привязки не гасил бы сессию, а утечка таблицы давала бы готовые учётные данные.
/// </para>
/// <para>
/// <c>device_id</c> уникален глобально: идентификатор устройства один на установку и не
/// переиспользуется другим аккаунтом (в этом случае API отвечает
/// <c>409 quickSignIn.device.taken</c>, а не молча передаёт владение).
/// </para>
/// <para>
/// Частичные индексы обслуживают два разных запроса: подсчёт активных привязок пользователя
/// (<c>revoked_at IS NULL</c>) и уборку отозванных (<c>revoked_at IS NOT NULL</c>).
/// Check-ограничение дублирует доменное правило счётчика: в базе не может появиться
/// <c>failed_attempts</c> вне <c>0..MAX_QUICK_SIGN_IN_ATTEMPTS</c>.
/// </para>
/// </remarks>
public class QuickSignInDeviceConfiguration : IEntityTypeConfiguration<QuickSignInDevice>
{
    public void Configure(EntityTypeBuilder<QuickSignInDevice> builder)
    {
        builder.ToTable("quick_sign_in_devices", table =>
        {
            table.HasCheckConstraint(
                "ck_quick_sign_in_devices_failed_attempts",
                FormattableString.Invariant(
                    $"failed_attempts BETWEEN 0 AND {Constants.MAX_QUICK_SIGN_IN_ATTEMPTS}"));
            table.HasCheckConstraint(
                "ck_quick_sign_in_devices_device_key_hash",
                "char_length(device_key_hash) > 0");
            table.HasCheckConstraint(
                "ck_quick_sign_in_devices_pin_hash",
                "char_length(pin_hash) > 0");
        });

        builder.HasKey(x => x.Id).HasName("pk_quick_sign_in_devices");

        // UUIDv7 генерирует домен (Entity..ctor) — база значение не подставляет.
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        builder.Property(x => x.UserId).HasColumnName("user_id");
        builder.Property(x => x.DeviceId).HasColumnName("device_id");
        builder.Property(x => x.DeviceKeyHash)
            .HasColumnName("device_key_hash")
            .HasMaxLength(Constants.MAX_QUICK_SIGN_IN_HASH_LENGTH)
            .IsRequired();
        builder.Property(x => x.PinHash)
            .HasColumnName("pin_hash")
            .HasMaxLength(Constants.MAX_QUICK_SIGN_IN_HASH_LENGTH)
            .IsRequired();
        builder.Property(x => x.FailedAttempts).HasColumnName("failed_attempts").HasDefaultValue(0);
        builder.Property(x => x.RevokedAt).HasColumnName("revoked_at");
        builder.Property(x => x.LastUsedAt).HasColumnName("last_used_at").IsRequired();

        // Удаление аккаунта уносит привязки каскадом: без владельца привязка бесполезна.
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_quick_sign_in_devices_users_user_id")
            .OnDelete(DeleteBehavior.Cascade);

        // Один идентификатор устройства — одна привязка на весь сервис.
        builder.HasIndex(x => x.DeviceId)
            .IsUnique()
            .HasDatabaseName("ux_quick_sign_in_devices_device_id");

        // Предел активных привязок читается по user_id, поэтому индекс частичный:
        // отозванные строки в подсчёт не входят и в индексе не нужны.
        builder.HasIndex(x => x.UserId)
            .HasDatabaseName("ix_quick_sign_in_devices_user_id_active")
            .HasFilter("revoked_at IS NULL");

        // Отозванные привязки ищет уборка; живые строки в этот индекс не попадают.
        builder.HasIndex(x => x.RevokedAt)
            .HasDatabaseName("ix_quick_sign_in_devices_revoked_at")
            .HasFilter("revoked_at IS NOT NULL");
    }
}
