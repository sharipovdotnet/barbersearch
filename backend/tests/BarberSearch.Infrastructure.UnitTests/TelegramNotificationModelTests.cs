using BarberSearch.Domain.TelegramNotifications;
using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Проверяет EF-модель очереди Telegram-уведомлений без подключения к базе: таблица и
/// колонки, check'и вида и доставки, уникальный ключ брони, индекс доставки, каскад user и
/// отсутствие имени клиента, <c>read_at</c> и внешнего ключа на бронь.
/// </summary>
public class TelegramNotificationModelTests
{
    [Fact]
    public void TableAndColumns_MatchTheContract()
    {
        var model = BuildModel();
        var entity = model.FindEntityType(typeof(TelegramNotification));

        Assert.NotNull(entity);
        Assert.Equal("telegram_notifications", entity.GetTableName());
        Assert.Equal("pk_telegram_notifications", entity.GetKeys().Single().GetName());
        Assert.Equal(
            [
                "barber_name", "booking_id", "created_at", "delivery", "delivery_attempts",
                "id", "kind", "last_error", "next_attempt_at", "salon_name",
                "salon_time_zone_id", "service_name", "start_at", "updated_at", "user_id"
            ],
            entity.GetProperties()
                .Select(property => property.GetColumnName())
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray());
    }

    [Fact]
    public void Table_HasNoCustomerNameReadAtOrBarberRequestId()
    {
        var model = BuildModel();
        var entity = model.FindEntityType(typeof(TelegramNotification));

        Assert.NotNull(entity);

        // Имени клиента нет вовсе: мастерские Telegram-события его не переносят (152-ФЗ).
        Assert.DoesNotContain(
            entity.GetProperties(),
            property => property.GetColumnName() == "customer_name");
        Assert.DoesNotContain(
            entity.GetProperties(),
            property => property.GetColumnName() == "read_at");
        Assert.DoesNotContain(
            entity.GetProperties(),
            property => property.GetColumnName() == "barber_request_id");
    }

    [Fact]
    public void KindDeliveryAndSnapshotColumns_AreConfigured()
    {
        var model = BuildModel();
        var entity = model.FindEntityType(typeof(TelegramNotification));

        Assert.NotNull(entity);

        var kind = entity.FindProperty(nameof(TelegramNotification.Kind));
        Assert.NotNull(kind);
        Assert.Equal(typeof(TelegramNotificationKind), kind.ClrType);
        Assert.Equal("text", kind.GetColumnType());

        var delivery = entity.FindProperty(nameof(TelegramNotification.Delivery));
        Assert.NotNull(delivery);
        Assert.Equal(typeof(TelegramNotificationDelivery), delivery.ClrType);
        Assert.Equal("text", delivery.GetColumnType());

        Assert.Equal(200, entity.FindProperty(nameof(TelegramNotification.SalonName))!.GetMaxLength());
        Assert.Equal(120, entity.FindProperty(nameof(TelegramNotification.BarberName))!.GetMaxLength());
        Assert.Equal(200, entity.FindProperty(nameof(TelegramNotification.ServiceName))!.GetMaxLength());
        Assert.Equal(100, entity.FindProperty(nameof(TelegramNotification.SalonTimeZoneId))!.GetMaxLength());
        Assert.Equal(500, entity.FindProperty(nameof(TelegramNotification.LastError))!.GetMaxLength());

        Assert.False(entity.FindProperty(nameof(TelegramNotification.UserId))!.IsNullable);
        Assert.False(entity.FindProperty(nameof(TelegramNotification.BookingId))!.IsNullable);
        Assert.False(entity.FindProperty(nameof(TelegramNotification.StartAt))!.IsNullable);
    }

    [Fact]
    public void ChecksForeignKeyAndIndexes_ArePresent()
    {
        var model = BuildModel();
        var entity = model.FindEntityType(typeof(TelegramNotification));

        Assert.NotNull(entity);

        Assert.Equal(
            "kind IN ('Reminder', 'BookingCreatedByCustomer', 'BookingCreatedByBarber', " +
            "'BookingConfirmed', 'BookingCancelledByBarber', 'BookingRescheduledByBarber', " +
            "'BookingCancelledByCustomer', 'BookingRescheduledByCustomer', 'BarberBookingCreated', " +
            "'BarberBookingCancelled')",
            Assert.Single(
                entity.GetCheckConstraints(),
                check => check.Name == "ck_telegram_notifications_kind").Sql);
        Assert.Equal(
            "delivery IN ('Pending', 'Sent', 'Skipped', 'Failed')",
            Assert.Single(
                entity.GetCheckConstraints(),
                check => check.Name == "ck_telegram_notifications_delivery").Sql);
        Assert.Equal(
            "delivery_attempts BETWEEN 0 AND 5",
            Assert.Single(
                entity.GetCheckConstraints(),
                check => check.Name == "ck_telegram_notifications_delivery_attempts").Sql);

        var foreignKey = Assert.Single(entity.GetForeignKeys());
        Assert.Equal(
            "fk_telegram_notifications_users_user_id",
            foreignKey.GetConstraintName());
        Assert.Equal(DeleteBehavior.Cascade, foreignKey.DeleteBehavior);
        Assert.Equal(typeof(User), foreignKey.PrincipalEntityType.ClrType);
        Assert.Equal("user_id", Assert.Single(foreignKey.Properties).GetColumnName());

        var booking = Assert.Single(
            entity.GetIndexes(),
            index => index.GetDatabaseName() == "ux_telegram_notifications_booking_id");
        Assert.True(booking.IsUnique);
        Assert.Equal(
            ["booking_id", "kind", "start_at"],
            booking.Properties.Select(property => property.GetColumnName()).ToArray());

        var dispatch = Assert.Single(
            entity.GetIndexes(),
            index => index.GetDatabaseName() == "ix_telegram_notifications_dispatch");
        Assert.False(dispatch.IsUnique);
        Assert.Equal("created_at", Assert.Single(dispatch.Properties).GetColumnName());
        Assert.Equal("delivery = 'Pending' AND delivery_attempts < 5", dispatch.GetFilter());

        var user = Assert.Single(
            entity.GetIndexes(),
            index => index.GetDatabaseName() == "ix_telegram_notifications_user_id");
        Assert.False(user.IsUnique);
        Assert.Equal("user_id", Assert.Single(user.Properties).GetColumnName());
    }

    [Fact]
    public void Migration_AddTelegramNotificationsExistsAndSnapshotMatchesModel()
    {
        using var context = CreateContext();

        Assert.Contains(
            "20270101203228_AddTelegramNotifications",
            context.Database.GetMigrations());

        // Снимок модели обновлён вместе с миграцией: следующая миграция не должна
        // неожиданно «находить» незакоммиченные изменения.
        Assert.False(context.Database.HasPendingModelChanges());
    }

    private static IModel BuildModel()
    {
        using var context = CreateContext();

        return context.GetService<IDesignTimeModel>().Model;
    }

    private static ApplicationDbContext CreateContext()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Port=59999;Database=unused;Username=test;Password=test")
            .Options);
}
