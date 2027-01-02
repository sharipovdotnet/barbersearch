using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BarberSearch.Infrastructure.Postgresql.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "client_telegram_settings",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    telegram_chat_id = table.Column<long>(type: "bigint", nullable: true),
                    telegram_linked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    telegram_link_code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    telegram_link_code_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_client_telegram_settings", x => x.user_id);
                    table.CheckConstraint("ck_client_telegram_settings_telegram_code_hash", "telegram_link_code_hash IS NULL OR char_length(telegram_link_code_hash) = 64");
                    table.CheckConstraint("ck_client_telegram_settings_telegram_code_pair", "(telegram_link_code_hash IS NULL) = (telegram_link_code_expires_at IS NULL)");
                    table.ForeignKey(
                        name: "fk_client_telegram_settings_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "telegram_notifications",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: false),
                    start_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    salon_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    barber_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    service_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    salon_time_zone_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    delivery = table.Column<string>(type: "text", nullable: false),
                    delivery_attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_telegram_notifications", x => x.id);
                    table.CheckConstraint("ck_telegram_notifications_delivery", "delivery IN ('Pending', 'Sent', 'Skipped', 'Failed')");
                    table.CheckConstraint("ck_telegram_notifications_delivery_attempts", "delivery_attempts BETWEEN 0 AND 5");
                    table.CheckConstraint("ck_telegram_notifications_kind", "kind IN ('Reminder', 'BookingCreatedByCustomer', 'BookingCreatedByBarber', 'BookingConfirmed', 'BookingCancelledByBarber', 'BookingRescheduledByBarber', 'BookingCancelledByCustomer', 'BookingRescheduledByCustomer', 'BarberBookingCreated', 'BarberBookingCancelled')");
                    table.ForeignKey(
                        name: "fk_telegram_notifications_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_client_telegram_settings_telegram_chat_id",
                table: "client_telegram_settings",
                column: "telegram_chat_id",
                unique: true,
                filter: "telegram_chat_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_client_telegram_settings_telegram_link_code_hash",
                table: "client_telegram_settings",
                column: "telegram_link_code_hash",
                unique: true,
                filter: "telegram_link_code_hash IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_telegram_notifications_dispatch",
                table: "telegram_notifications",
                column: "created_at",
                filter: "delivery = 'Pending' AND delivery_attempts < 5");

            migrationBuilder.CreateIndex(
                name: "ix_telegram_notifications_user_id",
                table: "telegram_notifications",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ux_telegram_notifications_booking_id",
                table: "telegram_notifications",
                columns: new[] { "booking_id", "kind", "start_at" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "client_telegram_settings");

            migrationBuilder.DropTable(
                name: "telegram_notifications");
        }
    }
}
