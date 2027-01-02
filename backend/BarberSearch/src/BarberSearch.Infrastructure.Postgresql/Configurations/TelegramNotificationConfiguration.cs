using BarberSearch.Domain;
using BarberSearch.Domain.TelegramNotifications;
using BarberSearch.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BarberSearch.Infrastructure.Postgresql.Configurations;

/// <summary>
/// Конфигурация таблицы <c>telegram_notifications</c> — очередь Telegram-уведомлений о визите.
/// </summary>
/// <remarks>
/// <para>
/// Таблица — снимок на момент создания: названия салона, мастера и услуги и пояс салона не
/// пересчитываются, поэтому внешних ключей на каталог нет. Имени клиента в строке нет вовсе:
/// в отличие от push мастерские события Telegram его не переносят (152-ФЗ). Нет и
/// <c>read_at</c>: это доставка, а не инбокс.
/// </para>
/// <para>
/// Уникальный индекс <c>ux_telegram_notifications_booking_id</c> по тройке
/// <c>(booking_id, kind, start_at)</c>: на один визит и его время — не больше одного
/// уведомления каждого вида, поэтому событие создания, напоминание и события статуса
/// сосуществуют, а повторный тик и второй экземпляр приложения дублей не создают
/// (<c>INSERT … ON CONFLICT DO NOTHING</c>). <c>start_at</c> в ключе нужен повторным
/// переносам: каждый новый целевой момент — отдельное событие.
/// </para>
/// <para>
/// <c>ix_telegram_notifications_dispatch</c> повторяет фильтр выборки доставки:
/// <c>delivery = Pending AND delivery_attempts &lt; 5</c>, ключ — <c>created_at</c>.
/// <c>user_id</c> — внешний ключ на <c>users</c> с <c>ON DELETE CASCADE</c>; на бронь FK нет:
/// снимок повода переживает удаление.
/// </para>
/// </remarks>
public class TelegramNotificationConfiguration : IEntityTypeConfiguration<TelegramNotification>
{
    public void Configure(EntityTypeBuilder<TelegramNotification> builder)
    {
        builder.ToTable("telegram_notifications", table =>
        {
            table.HasCheckConstraint(
                "ck_telegram_notifications_kind",
                CheckConstraintSql.EnumIn<TelegramNotificationKind>("kind"));
            table.HasCheckConstraint(
                "ck_telegram_notifications_delivery",
                CheckConstraintSql.EnumIn<TelegramNotificationDelivery>("delivery"));
            table.HasCheckConstraint(
                "ck_telegram_notifications_delivery_attempts",
                FormattableString.Invariant(
                    $"delivery_attempts BETWEEN 0 AND {Constants.MAX_NOTIFICATION_DELIVERY_ATTEMPTS}"));
        });

        builder.HasKey(x => x.Id).HasName("pk_telegram_notifications");

        // UUIDv7 генерирует домен (Entity..ctor) — база значение не подставляет.
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        builder.Property(x => x.UserId).HasColumnName("user_id");
        builder.Property(x => x.Kind).HasColumnName("kind").HasConversion<string>();
        builder.Property(x => x.BookingId).HasColumnName("booking_id");
        builder.Property(x => x.StartAt).HasColumnName("start_at");

        builder.Property(x => x.SalonName)
            .HasColumnName("salon_name")
            .HasMaxLength(Constants.MAX_NOTIFICATION_SALON_NAME_LENGTH);
        builder.Property(x => x.BarberName)
            .HasColumnName("barber_name")
            .HasMaxLength(Constants.MAX_NOTIFICATION_BARBER_NAME_LENGTH);
        builder.Property(x => x.ServiceName)
            .HasColumnName("service_name")
            .HasMaxLength(Constants.MAX_NOTIFICATION_SERVICE_NAME_LENGTH);
        builder.Property(x => x.SalonTimeZoneId)
            .HasColumnName("salon_time_zone_id")
            .HasMaxLength(Constants.MAX_NOTIFICATION_TIME_ZONE_ID_LENGTH);

        builder.Property(x => x.Delivery).HasColumnName("delivery").HasConversion<string>();
        builder.Property(x => x.DeliveryAttempts).HasColumnName("delivery_attempts");
        builder.Property(x => x.NextAttemptAt).HasColumnName("next_attempt_at");
        builder.Property(x => x.LastError)
            .HasColumnName("last_error")
            .HasMaxLength(Constants.MAX_NOTIFICATION_LAST_ERROR_LENGTH);

        // Удаление аккаунта уносит и его очередь: без владельца строка — псевдонимизированный
        // след пользователя, который не должен жить до ретенции.
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_telegram_notifications_users_user_id")
            .OnDelete(DeleteBehavior.Cascade);

        // На один визит и его время — одно уведомление каждого вида: повторный тик безопасен,
        // а повторный перенос на новое время создаёт новую строку.
        builder.HasIndex(x => new { x.BookingId, x.Kind, x.StartAt })
            .IsUnique()
            .HasDatabaseName("ux_telegram_notifications_booking_id");

        // Получатель читается при доставке и для диагностики.
        builder.HasIndex(x => x.UserId)
            .HasDatabaseName("ix_telegram_notifications_user_id");

        // Вход доставки совпадает с запросом claim: delivery = Pending, попытки не исчерпаны,
        // порядок по created_at. Окончательно неудавшиеся строки в индекс не входят.
        builder.HasIndex(x => x.CreatedAt)
            .HasFilter(FormattableString.Invariant(
                $"delivery = {CheckConstraintSql.EnumLiteral(TelegramNotificationDelivery.Pending)} AND delivery_attempts < {Constants.MAX_NOTIFICATION_DELIVERY_ATTEMPTS}"))
            .HasDatabaseName("ix_telegram_notifications_dispatch");
    }
}
