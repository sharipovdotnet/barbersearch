using BarberSearch.Domain;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BarberSearch.Infrastructure.Postgresql.Configurations;

/// <summary>
/// Конфигурация таблицы <c>support_messages</c> — дочерней сущности обращения.
/// </summary>
/// <remarks>
/// Сообщения неизменяемы: <c>updated_at</c> у них нет, а <c>xmin</c> не нужен. Уникальный
/// индекс <c>(request_id, client_message_id)</c> — последняя линия идемпотентности: повтор
/// с тем же ключом не создаёт дубль, гонка приходит как <c>support.update.uniqueViolation</c>.
/// Длина тела и ключа продублирована check-ограничениями, чтобы строка сверх предела не
/// попала в таблицу в обход домена.
/// </remarks>
public class SupportMessageConfiguration : IEntityTypeConfiguration<SupportMessage>
{
    public void Configure(EntityTypeBuilder<SupportMessage> builder)
    {
        builder.ToTable("support_messages", table =>
        {
            table.HasCheckConstraint(
                "ck_support_messages_sender",
                CheckConstraintSql.EnumIn<SupportMessageSender>("sender"));
            table.HasCheckConstraint(
                "ck_support_messages_body",
                FormattableString.Invariant(
                    $"char_length(body) BETWEEN 1 AND {Constants.MAX_SUPPORT_MESSAGE_LENGTH}"));
            table.HasCheckConstraint(
                "ck_support_messages_client_message_id",
                FormattableString.Invariant(
                    $"char_length(client_message_id) BETWEEN 1 AND {Constants.MAX_SUPPORT_CLIENT_MESSAGE_ID_LENGTH}"));
        });

        builder.HasKey(x => x.Id).HasName("pk_support_messages");

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");

        // Сообщение неизменяемо: UpdatedAt базовой сущности не хранится.
        builder.Ignore(x => x.UpdatedAt);

        builder.Property(x => x.RequestId).HasColumnName("request_id");
        builder.Property(x => x.Sender).HasColumnName("sender").HasConversion<string>();
        builder.Property(x => x.AuthorUserId).HasColumnName("author_user_id");
        builder.Property(x => x.Body)
            .HasColumnName("body")
            .HasMaxLength(Constants.MAX_SUPPORT_MESSAGE_LENGTH)
            .IsRequired();
        builder.Property(x => x.ClientMessageId)
            .HasColumnName("client_message_id")
            .HasMaxLength(Constants.MAX_SUPPORT_CLIENT_MESSAGE_ID_LENGTH)
            .IsRequired();

        // Ребёнок живёт только вместе с обращением; удаление обращения уносит сообщения.
        builder.HasOne(x => x.Request)
            .WithMany(request => request.Messages)
            .HasForeignKey(x => x.RequestId)
            .HasConstraintName("fk_support_messages_support_requests_request_id")
            .OnDelete(DeleteBehavior.Cascade);

        // Автор-администратор может быть удалён — ссылка обнуляется, сообщение остаётся.
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.AuthorUserId)
            .HasConstraintName("fk_support_messages_users_author_user_id")
            .OnDelete(DeleteBehavior.SetNull);

        // Идемпотентность: один clientMessageId на обращение.
        builder.HasIndex(x => new { x.RequestId, x.ClientMessageId })
            .IsUnique()
            .HasDatabaseName("ux_support_messages_request_client_message_id");

        // Лента сообщений обращения по (created_at, id).
        builder.HasIndex(x => new { x.RequestId, x.CreatedAt, x.Id })
            .HasDatabaseName("ix_support_messages_request_created_at_id");

        // FK на автора: удаление администратора не должно сканировать таблицу сообщений.
        builder.HasIndex(x => x.AuthorUserId)
            .HasDatabaseName("ix_support_messages_author_user_id");
    }
}
