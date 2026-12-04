using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProfileFreshness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "origin",
                table: "profile_versions",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "profile_reminders",
                table: "notification_settings",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "public_content_updated_at",
                table: "member_profiles",
                type: "timestamp with time zone",
                nullable: true);

            // Issue 835 (D542): existing members start from the last time what others see changed, as D436 showed it (the
            // latest profile version, or their gender, pronouns, age or orientation as shown), so nobody is reminded at once.
            migrationBuilder.Sql("""
                UPDATE member_profiles p SET public_content_updated_at = latest.at
                FROM (
                    SELECT account_id, max(at) AS at FROM (
                        SELECT account_id, captured_at AS at FROM profile_versions
                        UNION ALL SELECT account_id, presentation_changed_at FROM member_identities WHERE presentation_changed_at IS NOT NULL
                        UNION ALL SELECT account_id, orientation_changed_at FROM member_identities WHERE orientation_changed_at IS NOT NULL
                    ) changes GROUP BY account_id
                ) latest
                WHERE latest.account_id = p.account_id;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "origin",
                table: "profile_versions");

            migrationBuilder.DropColumn(
                name: "profile_reminders",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "public_content_updated_at",
                table: "member_profiles");
        }
    }
}
