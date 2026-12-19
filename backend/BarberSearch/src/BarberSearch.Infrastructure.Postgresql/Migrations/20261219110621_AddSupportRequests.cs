using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BarberSearch.Infrastructure.Postgresql.Migrations
{
    /// <inheritdoc />
    public partial class AddSupportRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "support_requests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    topic = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    last_message_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    customer_last_read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    operator_last_read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_support_requests", x => x.id);
                    table.CheckConstraint("ck_support_requests_closed_at", "((status = 'Closed' AND closed_at IS NOT NULL) OR (status <> 'Closed' AND closed_at IS NULL))");
                    table.CheckConstraint("ck_support_requests_status", "status IN ('AwaitingSupport', 'AwaitingCustomer', 'Closed')");
                    table.CheckConstraint("ck_support_requests_topic", "topic IN ('Booking', 'Payment', 'Account', 'Other')");
                    table.ForeignKey(
                        name: "fk_support_requests_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "support_messages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sender = table.Column<string>(type: "text", nullable: false),
                    author_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    body = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    client_message_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_support_messages", x => x.id);
                    table.CheckConstraint("ck_support_messages_body", "char_length(body) BETWEEN 1 AND 2000");
                    table.CheckConstraint("ck_support_messages_client_message_id", "char_length(client_message_id) BETWEEN 1 AND 64");
                    table.CheckConstraint("ck_support_messages_sender", "sender IN ('Customer', 'Operator')");
                    table.ForeignKey(
                        name: "fk_support_messages_support_requests_request_id",
                        column: x => x.request_id,
                        principalTable: "support_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_support_messages_users_author_user_id",
                        column: x => x.author_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_support_messages_author_user_id",
                table: "support_messages",
                column: "author_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_support_messages_request_created_at_id",
                table: "support_messages",
                columns: new[] { "request_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ux_support_messages_request_client_message_id",
                table: "support_messages",
                columns: new[] { "request_id", "client_message_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_support_requests_last_message_at_id",
                table: "support_requests",
                columns: new[] { "last_message_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_support_requests_status_last_message_at_id",
                table: "support_requests",
                columns: new[] { "status", "last_message_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_support_requests_user_id_last_message_at",
                table: "support_requests",
                columns: new[] { "user_id", "last_message_at", "id" },
                descending: new[] { false, true, true });

            migrationBuilder.CreateIndex(
                name: "ux_support_requests_active_user",
                table: "support_requests",
                column: "user_id",
                unique: true,
                filter: "status <> 'Closed'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "support_messages");

            migrationBuilder.DropTable(
                name: "support_requests");
        }
    }
}
