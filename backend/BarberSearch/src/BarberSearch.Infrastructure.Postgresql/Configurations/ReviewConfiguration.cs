using BarberSearch.Domain;
using BarberSearch.Domain.Reviews;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BarberSearch.Infrastructure.Postgresql.Configurations;

/// <summary>
/// Конфигурация таблицы <c>reviews</c> — агрегатного корня отзыва.
/// </summary>
public class ReviewConfiguration : IEntityTypeConfiguration<Review>
{
    public void Configure(EntityTypeBuilder<Review> builder)
    {
        builder.ToTable("reviews", table =>
        {
            table.HasCheckConstraint(
                "ck_reviews_rating",
                FormattableString.Invariant(
                    $"rating BETWEEN {Constants.MIN_REVIEW_RATING} AND {Constants.MAX_REVIEW_RATING}"));
            table.HasCheckConstraint(
                "ck_reviews_text",
                FormattableString.Invariant(
                    $"text IS NULL OR char_length(text) <= {Constants.MAX_TEXT_LENGTH}"));
            table.HasCheckConstraint(
                "ck_reviews_idempotency_key",
                FormattableString.Invariant(
                    $"idempotency_key IS NULL OR char_length(idempotency_key) BETWEEN 1 AND {Constants.MAX_IDEMPOTENCY_KEY_LENGTH}"));
        });

        builder.HasKey(x => x.Id).HasName("pk_reviews");

        // Оптимистическая блокировка: конкурентный UPDATE не перезаписывает чужую правку (R-05).
        builder.UseXminConcurrencyToken();

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        builder.Property(x => x.BookingId).HasColumnName("booking_id");
        builder.Property(x => x.BarberProfileId).HasColumnName("barber_profile_id");
        builder.Property(x => x.UserId).HasColumnName("user_id");
        builder.Property(x => x.Rating).HasColumnName("rating");
        builder.Property(x => x.Text)
            .HasColumnName("text")
            .HasMaxLength(Constants.MAX_TEXT_LENGTH);
        builder.Property(x => x.IsPublished).HasColumnName("is_published");
        builder.Property(x => x.IdempotencyKey)
            .HasColumnName("idempotency_key")
            .HasMaxLength(Constants.MAX_IDEMPOTENCY_KEY_LENGTH);

        // У одной брони может быть только один отзыв: правило домен не выражает.
        builder.HasIndex(x => x.BookingId)
            .IsUnique()
            .HasDatabaseName("ux_reviews_booking_id");

        // Отзывы барбера для его карточки: свежие сверху.
        builder.HasIndex(x => new { x.BarberProfileId, x.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("ix_reviews_barber_profile_id_created_at");

        // Очередь модерации: скрытые отзывы всех барберов, дольше всех ждущие сверху.
        // Ключ — updated_at (момент входа в очередь), а не created_at: правка опубликованного
        // отзыва возвращает строку в очередь (R-35), и по created_at она встала бы в начало
        // с «ожиданием» в месяцы. Частичный индекс: опубликованные строки в него не попадают.
        builder.HasIndex(x => new { x.UpdatedAt, x.Id })
            .HasFilter("is_published = false")
            .HasDatabaseName("ix_reviews_moderation_updated_at_id");

        // Админский список опубликованных: свежие сверху. Первый ключ — is_published:
        // EF не различает два индекса с одинаковым набором колонок, поэтому фильтр
        // по статусу входит в ключ, а частичный фильтр оставляет в индексе только
        // опубликованные строки.
        builder.HasIndex(x => new { x.IsPublished, x.CreatedAt, x.Id })
            .IsDescending(false, true, false)
            .HasFilter("is_published = true")
            .HasDatabaseName("ix_reviews_published_created_at_id");

        // Список «мои отзывы»: свежие сверху, оба статуса, keyset (user_id, created_at, id).
        builder.HasIndex(x => new { x.UserId, x.CreatedAt, x.Id })
            .IsDescending(false, true, false)
            .HasDatabaseName("ix_reviews_user_id_created_at_id");

        // Delta-синхронизация: порядок (updated_at, id) в пределах автора.
        builder.HasIndex(x => new { x.UserId, x.UpdatedAt, x.Id })
            .HasDatabaseName("ix_reviews_user_id_updated_at_id");

        // Ключ идемпотентности уникален в пределах автора; отзывы без ключа в индекс не
        // попадают — старые строки и запросы без поля не конфликтуют между собой.
        builder.HasIndex(x => new { x.UserId, x.IdempotencyKey })
            .IsUnique()
            .HasFilter("idempotency_key IS NOT NULL")
            .HasDatabaseName("ux_reviews_user_id_idempotency_key");
    }
}
