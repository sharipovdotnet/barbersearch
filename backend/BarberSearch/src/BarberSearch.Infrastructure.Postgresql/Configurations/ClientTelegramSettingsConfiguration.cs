using BarberSearch.Domain.TelegramNotifications;
using BarberSearch.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BarberSearch.Infrastructure.Postgresql.Configurations;

/// <summary>
/// Конфигурация таблицы <c>client_telegram_settings</c> — настройки клиентского Telegram-чата.
/// </summary>
/// <remarks>
/// <para>
/// Ключ — <c>user_id</c>: строка одна на пользователя. Внешний ключ на <c>users</c> с
/// <c>ON DELETE CASCADE</c>: удаление аккаунта уносит и настройки, иначе строка осталась бы
/// без владельца.
/// </para>
/// <para>
/// Два частичных уникальных индекса закрывают правила: один чат — один пользователь сайта
/// (<c>telegram_chat_id</c>) и одноразовый код привязки, который не может быть выдан двум
/// пользователям одновременно (<c>telegram_link_code_hash</c>). Отдельно проверяется, что
/// хеш и срок кода заполнены вместе, а хеш — 64 hex-символа SHA-256.
/// </para>
/// </remarks>
public class ClientTelegramSettingsConfiguration
    : IEntityTypeConfiguration<ClientTelegramSettings>
{
    /// <summary>
    /// Длина SHA-256 в шестнадцатеричной записи — тот же формат, что у хеша кода привязки.
    /// </summary>
    private const int LINK_CODE_HASH_LENGTH = 64;

    public void Configure(EntityTypeBuilder<ClientTelegramSettings> builder)
    {
        builder.ToTable("client_telegram_settings", table =>
        {
            table.HasCheckConstraint(
                "ck_client_telegram_settings_telegram_code_pair",
                "(telegram_link_code_hash IS NULL) = (telegram_link_code_expires_at IS NULL)");
            table.HasCheckConstraint(
                "ck_client_telegram_settings_telegram_code_hash",
                FormattableString.Invariant(
                    $"telegram_link_code_hash IS NULL OR char_length(telegram_link_code_hash) = {LINK_CODE_HASH_LENGTH}"));
        });

        builder.HasKey(x => x.UserId).HasName("pk_client_telegram_settings");

        builder.Property(x => x.UserId).HasColumnName("user_id").ValueGeneratedNever();
        builder.Property(x => x.TelegramChatId).HasColumnName("telegram_chat_id");
        builder.Property(x => x.TelegramLinkedAt).HasColumnName("telegram_linked_at");
        builder.Property(x => x.TelegramLinkCodeHash)
            .HasColumnName("telegram_link_code_hash")
            .HasMaxLength(LINK_CODE_HASH_LENGTH);
        builder.Property(x => x.TelegramLinkCodeExpiresAt)
            .HasColumnName("telegram_link_code_expires_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        // Удаление пользователя уносит настройки: без владельца строка бесполезна.
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_client_telegram_settings_users_user_id")
            .OnDelete(DeleteBehavior.Cascade);

        // Один чат — один пользователь сайта: второй не привяжет тот же чат.
        builder.HasIndex(x => x.TelegramChatId)
            .IsUnique()
            .HasFilter("telegram_chat_id IS NOT NULL")
            .HasDatabaseName("ux_client_telegram_settings_telegram_chat_id");

        // Код привязки ищется вебхуком по хешу; уникальность исключает два одинаковых кода.
        builder.HasIndex(x => x.TelegramLinkCodeHash)
            .IsUnique()
            .HasFilter("telegram_link_code_hash IS NOT NULL")
            .HasDatabaseName("ux_client_telegram_settings_telegram_link_code_hash");
    }
}
