using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BarberSearch.Infrastructure.Postgresql.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramUsername : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_telegram_username_verified",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "telegram_username",
                table: "users",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "telegram_verification_code_hash",
                table: "users",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "telegram_verification_expires_at",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_telegram_username_verified",
                table: "barber_profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "telegram_username",
                table: "barber_profiles",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "telegram_verification_code_hash",
                table: "barber_profiles",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "telegram_verification_expires_at",
                table: "barber_profiles",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_users_telegram_verification_code_hash",
                table: "users",
                column: "telegram_verification_code_hash",
                unique: true,
                filter: "telegram_verification_code_hash IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_telegram_username",
                table: "users",
                sql: "telegram_username IS NULL OR (char_length(telegram_username) BETWEEN 5 AND 32 AND telegram_username ~ '^[a-z0-9_]+$')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_telegram_username_verified",
                table: "users",
                sql: "NOT is_telegram_username_verified OR telegram_username IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_telegram_verification_code",
                table: "users",
                sql: "(telegram_verification_code_hash IS NULL) = (telegram_verification_expires_at IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_telegram_verification_code_hash",
                table: "users",
                sql: "telegram_verification_code_hash IS NULL OR telegram_verification_code_hash ~ '^[0-9a-f]{64}$'");

            migrationBuilder.CreateIndex(
                name: "ux_barber_profiles_telegram_verification_code_hash",
                table: "barber_profiles",
                column: "telegram_verification_code_hash",
                unique: true,
                filter: "telegram_verification_code_hash IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_profiles_telegram_username",
                table: "barber_profiles",
                sql: "telegram_username IS NULL OR (char_length(telegram_username) BETWEEN 5 AND 32 AND telegram_username ~ '^[a-z0-9_]+$')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_profiles_telegram_username_verified",
                table: "barber_profiles",
                sql: "NOT is_telegram_username_verified OR telegram_username IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_profiles_telegram_verification_code",
                table: "barber_profiles",
                sql: "(telegram_verification_code_hash IS NULL) = (telegram_verification_expires_at IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_profiles_telegram_verification_code_hash",
                table: "barber_profiles",
                sql: "telegram_verification_code_hash IS NULL OR telegram_verification_code_hash ~ '^[0-9a-f]{64}$'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_users_telegram_verification_code_hash",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_telegram_username",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_telegram_username_verified",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_telegram_verification_code",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_telegram_verification_code_hash",
                table: "users");

            migrationBuilder.DropIndex(
                name: "ux_barber_profiles_telegram_verification_code_hash",
                table: "barber_profiles");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_profiles_telegram_username",
                table: "barber_profiles");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_profiles_telegram_username_verified",
                table: "barber_profiles");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_profiles_telegram_verification_code",
                table: "barber_profiles");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_profiles_telegram_verification_code_hash",
                table: "barber_profiles");

            migrationBuilder.DropColumn(
                name: "is_telegram_username_verified",
                table: "users");

            migrationBuilder.DropColumn(
                name: "telegram_username",
                table: "users");

            migrationBuilder.DropColumn(
                name: "telegram_verification_code_hash",
                table: "users");

            migrationBuilder.DropColumn(
                name: "telegram_verification_expires_at",
                table: "users");

            migrationBuilder.DropColumn(
                name: "is_telegram_username_verified",
                table: "barber_profiles");

            migrationBuilder.DropColumn(
                name: "telegram_username",
                table: "barber_profiles");

            migrationBuilder.DropColumn(
                name: "telegram_verification_code_hash",
                table: "barber_profiles");

            migrationBuilder.DropColumn(
                name: "telegram_verification_expires_at",
                table: "barber_profiles");
        }
    }
}
