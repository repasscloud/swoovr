using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BotHandoffPhotos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "shares_photos",
                table: "bot_handoffs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "media_id",
                table: "bot_handoff_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "photos_offered",
                table: "bot_conversation_states",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "ix_bot_handoff_messages_media_id",
                table: "bot_handoff_messages",
                column: "media_id",
                unique: true,
                filter: "media_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_bot_handoff_messages_media_id",
                table: "bot_handoff_messages");

            migrationBuilder.DropColumn(
                name: "shares_photos",
                table: "bot_handoffs");

            migrationBuilder.DropColumn(
                name: "media_id",
                table: "bot_handoff_messages");

            migrationBuilder.DropColumn(
                name: "photos_offered",
                table: "bot_conversation_states");
        }
    }
}
