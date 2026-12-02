using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BotHandoffThread : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "shares_follow_ups",
                table: "bot_handoffs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "follow_ups_offered",
                table: "bot_conversation_states",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "bot_handoff_messages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    handoff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    message_id = table.Column<Guid>(type: "uuid", nullable: true),
                    from_team = table.Column<bool>(type: "boolean", nullable: false),
                    text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bot_handoff_messages", x => x.id);
                    table.ForeignKey(
                        name: "fk_bot_handoff_messages_bot_handoffs_handoff_id",
                        column: x => x.handoff_id,
                        principalTable: "bot_handoffs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bot_handoff_messages_handoff_id_sent_at",
                table: "bot_handoff_messages",
                columns: new[] { "handoff_id", "sent_at" });

            migrationBuilder.CreateIndex(
                name: "ix_bot_handoff_messages_message_id",
                table: "bot_handoff_messages",
                column: "message_id",
                unique: true,
                filter: "message_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bot_handoff_messages");

            migrationBuilder.DropColumn(
                name: "shares_follow_ups",
                table: "bot_handoffs");

            migrationBuilder.DropColumn(
                name: "follow_ups_offered",
                table: "bot_conversation_states");
        }
    }
}
