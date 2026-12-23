using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BarberSearch.Infrastructure.Postgresql.Configurations;

/// <summary>
/// Конфигурация таблицы <c>sync_tombstones</c> — tombstone-удалений для delta-синхронизации.
/// </summary>
/// <remarks>
/// Составной ключ <c>(user_id, resource, entity_id)</c> — одна строка на сущность.
/// FK на <c>users</c> с каскадом: удаление аккаунта уносит его tombstone, а жёсткое удаление
/// отзыва и избранного остаётся в доменных таблицах. Check-ограничение разрешает только
/// ресурсы с удалениями — брони, профиль и поддержка tombstone не пишут.
/// </remarks>
public sealed class SyncTombstoneConfiguration : IEntityTypeConfiguration<SyncTombstone>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<SyncTombstone> builder)
    {
        builder.ToTable("sync_tombstones", table =>
        {
            table.HasCheckConstraint(
                "ck_sync_tombstones_resource",
                "resource IN ('favorites', 'reviews')");
        });

        builder.HasKey(x => new { x.UserId, x.Resource, x.EntityId })
            .HasName("pk_sync_tombstones");

        builder.Property(x => x.UserId).HasColumnName("user_id");
        builder.Property(x => x.Resource).HasColumnName("resource");
        builder.Property(x => x.EntityId).HasColumnName("entity_id");
        builder.Property(x => x.DeletedAt).HasColumnName("deleted_at");

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_sync_tombstones_users_user_id")
            .OnDelete(DeleteBehavior.Cascade);

        // Дельта читает tombstone владельца по ресурсу в порядке (deleted_at, entity_id).
        builder.HasIndex(x => new { x.UserId, x.Resource, x.DeletedAt, x.EntityId })
            .HasDatabaseName("ix_sync_tombstones_user_id_resource_deleted_at_id");
    }
}
