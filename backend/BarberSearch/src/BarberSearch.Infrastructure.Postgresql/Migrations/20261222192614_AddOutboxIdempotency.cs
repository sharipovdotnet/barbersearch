using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BarberSearch.Infrastructure.Postgresql.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboxIdempotency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "idempotency_key",
                table: "support_requests",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "idempotency_key",
                table: "reviews",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "cancellation_idempotency_key",
                table: "bookings",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_support_requests_user_id_idempotency_key",
                table: "support_requests",
                columns: new[] { "user_id", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_support_requests_idempotency_key",
                table: "support_requests",
                sql: "idempotency_key IS NULL OR char_length(idempotency_key) BETWEEN 1 AND 128");

            migrationBuilder.CreateIndex(
                name: "ux_reviews_user_id_idempotency_key",
                table: "reviews",
                columns: new[] { "user_id", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_reviews_idempotency_key",
                table: "reviews",
                sql: "idempotency_key IS NULL OR char_length(idempotency_key) BETWEEN 1 AND 128");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_cancellation_idempotency_key",
                table: "bookings",
                sql: "cancellation_idempotency_key IS NULL OR char_length(cancellation_idempotency_key) BETWEEN 1 AND 128");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_support_requests_user_id_idempotency_key",
                table: "support_requests");

            migrationBuilder.DropCheckConstraint(
                name: "ck_support_requests_idempotency_key",
                table: "support_requests");

            migrationBuilder.DropIndex(
                name: "ux_reviews_user_id_idempotency_key",
                table: "reviews");

            migrationBuilder.DropCheckConstraint(
                name: "ck_reviews_idempotency_key",
                table: "reviews");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_cancellation_idempotency_key",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "idempotency_key",
                table: "support_requests");

            migrationBuilder.DropColumn(
                name: "idempotency_key",
                table: "reviews");

            migrationBuilder.DropColumn(
                name: "cancellation_idempotency_key",
                table: "bookings");
        }
    }
}
