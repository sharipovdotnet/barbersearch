using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BarberSearch.Infrastructure.Postgresql.Migrations
{
    /// <inheritdoc />
    public partial class AddUserSync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sync_tombstones",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    resource = table.Column<string>(type: "text", nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sync_tombstones", x => new { x.user_id, x.resource, x.entity_id });
                    table.CheckConstraint("ck_sync_tombstones_resource", "resource IN ('favorites', 'reviews')");
                    table.ForeignKey(
                        name: "fk_sync_tombstones_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_support_requests_user_id_updated_at_id",
                table: "support_requests",
                columns: new[] { "user_id", "updated_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_reviews_user_id_updated_at_id",
                table: "reviews",
                columns: new[] { "user_id", "updated_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_favorite_barbers_user_id_updated_at_id",
                table: "favorite_barbers",
                columns: new[] { "user_id", "updated_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_bookings_user_id_updated_at_id",
                table: "bookings",
                columns: new[] { "user_id", "updated_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_sync_tombstones_user_id_resource_deleted_at_id",
                table: "sync_tombstones",
                columns: new[] { "user_id", "resource", "deleted_at", "entity_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sync_tombstones");

            migrationBuilder.DropIndex(
                name: "ix_support_requests_user_id_updated_at_id",
                table: "support_requests");

            migrationBuilder.DropIndex(
                name: "ix_reviews_user_id_updated_at_id",
                table: "reviews");

            migrationBuilder.DropIndex(
                name: "ix_favorite_barbers_user_id_updated_at_id",
                table: "favorite_barbers");

            migrationBuilder.DropIndex(
                name: "ix_bookings_user_id_updated_at_id",
                table: "bookings");
        }
    }
}
