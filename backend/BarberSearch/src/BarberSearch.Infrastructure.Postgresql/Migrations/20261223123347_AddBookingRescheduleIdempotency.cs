using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BarberSearch.Infrastructure.Postgresql.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingRescheduleIdempotency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "reschedule_idempotency_key",
                table: "bookings",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_reschedule_idempotency_key",
                table: "bookings",
                sql: "reschedule_idempotency_key IS NULL OR char_length(reschedule_idempotency_key) BETWEEN 1 AND 128");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_reschedule_idempotency_key",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "reschedule_idempotency_key",
                table: "bookings");
        }
    }
}
