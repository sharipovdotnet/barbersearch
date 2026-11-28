using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BarberSearch.Infrastructure.Postgresql.Migrations
{
    /// <inheritdoc />
    public partial class AddBarberProfileBuffer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "buffer_minutes",
                table: "barber_profiles",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_profiles_buffer_minutes",
                table: "barber_profiles",
                sql: "buffer_minutes BETWEEN 0 AND 60");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_profiles_buffer_minutes",
                table: "barber_profiles");

            migrationBuilder.DropColumn(
                name: "buffer_minutes",
                table: "barber_profiles");
        }
    }
}
