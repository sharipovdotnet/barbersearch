using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BarberSearch.Infrastructure.Postgresql.Migrations
{
    /// <inheritdoc />
    public partial class AddBarberRequestDecisionPushNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_push_notifications_kind",
                table: "push_notifications");

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "start_at",
                table: "push_notifications",
                type: "timestamp with time zone",
                nullable: true,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone");

            migrationBuilder.AlterColumn<Guid>(
                name: "booking_id",
                table: "push_notifications",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "barber_request_id",
                table: "push_notifications",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_push_notifications_barber_request_id",
                table: "push_notifications",
                columns: new[] { "barber_request_id", "kind" },
                unique: true,
                filter: "barber_request_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_push_notifications_kind",
                table: "push_notifications",
                sql: "kind IN ('Reminder', 'BookingCreatedByCustomer', 'BookingCreatedByBarber', 'BookingConfirmed', 'BookingCancelledByBarber', 'BookingRescheduledByBarber', 'BookingCancelledByCustomer', 'BookingRescheduledByCustomer', 'BarberBookingCreated', 'BarberBookingCancelled', 'BarberRequestApproved', 'BarberRequestRejected')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_push_notifications_subject",
                table: "push_notifications",
                sql: "(booking_id IS NOT NULL AND start_at IS NOT NULL AND barber_request_id IS NULL) OR (booking_id IS NULL AND start_at IS NULL AND barber_request_id IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_push_notifications_barber_request_id",
                table: "push_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_push_notifications_kind",
                table: "push_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_push_notifications_subject",
                table: "push_notifications");

            migrationBuilder.DropColumn(
                name: "barber_request_id",
                table: "push_notifications");

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "start_at",
                table: "push_notifications",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)),
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "booking_id",
                table: "push_notifications",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_push_notifications_kind",
                table: "push_notifications",
                sql: "kind IN ('Reminder', 'BookingCreatedByCustomer', 'BookingCreatedByBarber', 'BookingConfirmed', 'BookingCancelledByBarber', 'BookingRescheduledByBarber', 'BookingCancelledByCustomer', 'BookingRescheduledByCustomer', 'BarberBookingCreated', 'BarberBookingCancelled')");
        }
    }
}
