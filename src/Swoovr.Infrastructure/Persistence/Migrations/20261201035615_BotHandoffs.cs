using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BotHandoffs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "handoff_id",
                table: "bot_conversation_states",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "pending_question_message_id",
                table: "bot_conversation_states",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "bot_handoffs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bot_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mode_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    flow_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    node_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    question = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    question_message_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    assignee_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    claimed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    replied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    question_erased_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bot_handoffs", x => x.id);
                    table.ForeignKey(
                        name: "fk_bot_handoffs_accounts_assignee_id",
                        column: x => x.assignee_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_bot_handoffs_accounts_bot_account_id",
                        column: x => x.bot_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bot_handoffs_accounts_member_account_id",
                        column: x => x.member_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bot_handoffs_conversations_conversation_id",
                        column: x => x.conversation_id,
                        principalTable: "conversations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bot_handoffs_assignee_id",
                table: "bot_handoffs",
                column: "assignee_id");

            migrationBuilder.CreateIndex(
                name: "ix_bot_handoffs_bot_account_id",
                table: "bot_handoffs",
                column: "bot_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_bot_handoffs_member_account_id",
                table: "bot_handoffs",
                column: "member_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_bot_handoffs_one_open",
                table: "bot_handoffs",
                column: "conversation_id",
                unique: true,
                filter: "status IN ('Pending', 'Assigned')");

            migrationBuilder.CreateIndex(
                name: "ix_bot_handoffs_status_created_at",
                table: "bot_handoffs",
                columns: new[] { "status", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bot_handoffs");

            migrationBuilder.DropColumn(
                name: "handoff_id",
                table: "bot_conversation_states");

            migrationBuilder.DropColumn(
                name: "pending_question_message_id",
                table: "bot_conversation_states");
        }
    }
}
