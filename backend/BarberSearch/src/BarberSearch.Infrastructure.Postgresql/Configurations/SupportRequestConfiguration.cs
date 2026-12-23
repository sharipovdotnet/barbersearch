using BarberSearch.Domain;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BarberSearch.Infrastructure.Postgresql.Configurations;

/// <summary>
/// Конфигурация таблицы <c>support_requests</c> — агрегатного корня обращения в поддержку.
/// </summary>
/// <remarks>
/// <para>
/// <c>UseXminConcurrencyToken()</c> защищает от одновременных ответов, прочтений и закрытий:
/// проигранный <c>xmin</c> приходит как <c>support.update.concurrencyConflict</c> и
/// переводится обработчиком в <c>409 support.request.conflict</c>.
/// </para>
/// <para>
/// Частичный уникальный индекс <c>ux_support_requests_active_user</c> — «одно активное
/// обращение на пользователя». Он ловит гонку двух <c>POST</c>, которую не видит
/// предпроверка; обработчик переводит <c>support.add.uniqueViolation</c> в
/// <c>409 support.request.alreadyActive</c>.
/// </para>
/// <para>
/// Обращение и сообщения сознательно **не** входят в allowlist <c>audit_log</c>: переписка —
/// персональные данные, а автор и время уже есть в сообщении, факт закрытия — в
/// <c>closed_at</c>. Поэтому <c>AuditTrail</c> не расширяется.
/// </para>
/// </remarks>
public class SupportRequestConfiguration : IEntityTypeConfiguration<SupportRequest>
{
    public void Configure(EntityTypeBuilder<SupportRequest> builder)
    {
        builder.ToTable("support_requests", table =>
        {
            table.HasCheckConstraint(
                "ck_support_requests_topic",
                CheckConstraintSql.EnumIn<SupportTopic>("topic"));
            table.HasCheckConstraint(
                "ck_support_requests_status",
                CheckConstraintSql.EnumIn<SupportRequestStatus>("status"));
            table.HasCheckConstraint(
                "ck_support_requests_closed_at",
                FormattableString.Invariant(
                    $"((status = {CheckConstraintSql.EnumLiteral(SupportRequestStatus.Closed)} AND closed_at IS NOT NULL) OR (status <> {CheckConstraintSql.EnumLiteral(SupportRequestStatus.Closed)} AND closed_at IS NULL))"));
            table.HasCheckConstraint(
                "ck_support_requests_idempotency_key",
                FormattableString.Invariant(
                    $"idempotency_key IS NULL OR char_length(idempotency_key) BETWEEN 1 AND {Constants.MAX_IDEMPOTENCY_KEY_LENGTH}"));
        });

        builder.HasKey(x => x.Id).HasName("pk_support_requests");

        // Оптимистическая блокировка: два оператора не затрут ответ или закрытие друг друга.
        builder.UseXminConcurrencyToken();

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        builder.Property(x => x.UserId).HasColumnName("user_id");
        builder.Property(x => x.Topic).HasColumnName("topic").HasConversion<string>();
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>();
        builder.Property(x => x.LastMessageAt).HasColumnName("last_message_at");
        builder.Property(x => x.ClosedAt).HasColumnName("closed_at");
        builder.Property(x => x.CustomerLastReadAt).HasColumnName("customer_last_read_at");
        builder.Property(x => x.OperatorLastReadAt).HasColumnName("operator_last_read_at");
        builder.Property(x => x.IdempotencyKey)
            .HasColumnName("idempotency_key")
            .HasMaxLength(Constants.MAX_IDEMPOTENCY_KEY_LENGTH);

        // Владелец удаляется — его обращения и сообщения уходят каскадом.
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_support_requests_users_user_id")
            .OnDelete(DeleteBehavior.Cascade);

        // Одно активное (не Closed) обращение на пользователя. Частичный индекс, а не
        // обычный уникальный: закрытых обращений в истории у пользователя может быть много.
        builder.HasIndex(x => x.UserId)
            .IsUnique()
            .HasFilter($"status <> {CheckConstraintSql.EnumLiteral(SupportRequestStatus.Closed)}")
            .HasDatabaseName("ux_support_requests_active_user");

        // Ключ идемпотентности уникален в пределах владельца; обращения без ключа в индекс
        // не попадают — старые строки и запросы без поля не конфликтуют между собой.
        builder.HasIndex(x => new { x.UserId, x.IdempotencyKey })
            .IsUnique()
            .HasFilter("idempotency_key IS NOT NULL")
            .HasDatabaseName("ux_support_requests_user_id_idempotency_key");

        // Очереди по статусу: equality на status, затем точный keyset-порядок
        // (last_message_at, id). Один btree читается вперёд для awaiting (ASC) и назад для
        // waiting/closed (DESC).
        builder.HasIndex(x => new { x.Status, x.LastMessageAt, x.Id })
            .HasDatabaseName("ix_support_requests_status_last_message_at_id");

        // Список «Все»: без фильтра статуса, порядок last_message_at DESC, id DESC.
        builder.HasIndex(x => new { x.LastMessageAt, x.Id })
            .HasDatabaseName("ix_support_requests_last_message_at_id");

        // Активное обращение и история пользователя: ведущая колонка user_id обслуживает и
        // каскадное удаление аккаунта, а порядок совпадает с клиентской историей.
        builder.HasIndex(x => new { x.UserId, x.LastMessageAt, x.Id })
            .IsDescending(false, true, true)
            .HasDatabaseName("ix_support_requests_user_id_last_message_at");

        // Delta-синхронизация поддержки: порядок (updated_at, id) в пределах владельца.
        builder.HasIndex(x => new { x.UserId, x.UpdatedAt, x.Id })
            .HasDatabaseName("ix_support_requests_user_id_updated_at_id");
    }
}
