using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BarberSearch.Infrastructure.Postgresql.Migrations
{
    /// <summary>
    /// Рабочий телефон мастера: nullable <c>phone_number</c> в <c>barber_profiles</c> и
    /// <c>barber_requests</c>. Колонки nullable, потому что заявки и профили, созданные до
    /// появления поля, должны оставаться читаемыми; новый профиль без номера не создаётся.
    /// </summary>
    public partial class AddBarberWorkPhone : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "phone_number",
                table: "barber_requests",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "phone_number",
                table: "barber_profiles",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "phone_number",
                table: "barber_requests");

            migrationBuilder.DropColumn(
                name: "phone_number",
                table: "barber_profiles");
        }
    }
}
