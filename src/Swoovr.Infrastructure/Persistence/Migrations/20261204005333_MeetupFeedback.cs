using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MeetupFeedback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "meetup_feedback",
                table: "notification_settings",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<Guid>(
                name: "meetup_id",
                table: "meeting_safety_sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "meetup_feedback",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    meetup_id = table.Column<Guid>(type: "uuid", nullable: true),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    about_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mode_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    choice = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reviewed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    review_outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_meetup_feedback", x => x.id);
                    table.ForeignKey(
                        name: "fk_meetup_feedback_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_meetup_feedback_meetups_meetup_id",
                        column: x => x.meetup_id,
                        principalTable: "meetups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_meeting_safety_sessions_meetup_id",
                table: "meeting_safety_sessions",
                column: "meetup_id");

            migrationBuilder.CreateIndex(
                name: "ix_meetup_feedback_about_account_id",
                table: "meetup_feedback",
                column: "about_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_meetup_feedback_account_id",
                table: "meetup_feedback",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_meetup_feedback_choice_reviewed_at_created_at",
                table: "meetup_feedback",
                columns: new[] { "choice", "reviewed_at", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_meetup_feedback_meetup_id_account_id",
                table: "meetup_feedback",
                columns: new[] { "meetup_id", "account_id" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_meeting_safety_sessions_meetups_meetup_id",
                table: "meeting_safety_sessions",
                column: "meetup_id",
                principalTable: "meetups",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_meeting_safety_sessions_meetups_meetup_id",
                table: "meeting_safety_sessions");

            migrationBuilder.DropTable(
                name: "meetup_feedback");

            migrationBuilder.DropIndex(
                name: "ix_meeting_safety_sessions_meetup_id",
                table: "meeting_safety_sessions");

            migrationBuilder.DropColumn(
                name: "meetup_feedback",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "meetup_id",
                table: "meeting_safety_sessions");
        }
    }
}
