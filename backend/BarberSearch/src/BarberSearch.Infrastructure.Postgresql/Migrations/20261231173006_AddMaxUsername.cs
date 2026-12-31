using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BarberSearch.Infrastructure.Postgresql.Migrations
{
    /// <inheritdoc />
    public partial class AddMaxUsername : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "max_username",
                table: "users",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "max_username",
                table: "barber_profiles",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_max_username",
                table: "users",
                sql: "max_username IS NULL OR (char_length(max_username) BETWEEN 5 AND 32 AND max_username ~ '^[a-z0-9_]+$')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_profiles_max_username",
                table: "barber_profiles",
                sql: "max_username IS NULL OR (char_length(max_username) BETWEEN 5 AND 32 AND max_username ~ '^[a-z0-9_]+$')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_users_max_username",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_profiles_max_username",
                table: "barber_profiles");

            migrationBuilder.DropColumn(
                name: "max_username",
                table: "users");

            migrationBuilder.DropColumn(
                name: "max_username",
                table: "barber_profiles");
        }
    }
}
