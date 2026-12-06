using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NotificationZonesAndChannels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "device_time_zone",
                table: "notification_settings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "device_time_zone_at",
                table: "notification_settings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "zone_follows_device",
                table: "notification_settings",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "email",
                table: "notification_mode_mutes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "push",
                table: "notification_mode_mutes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Issue 841 (D554): every existing mute row stays a muted mode (push and email both false). A member who chose a zone
            // other than the default keeps it as a fixed zone; everyone else follows their device from now on.
            migrationBuilder.Sql("UPDATE notification_settings SET zone_follows_device = false WHERE time_zone <> 'Australia/Adelaide';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Before D554 a row meant "muted": rows that still allow a channel would read as muted, so they go.
            migrationBuilder.Sql("DELETE FROM notification_mode_mutes WHERE push OR email;");

            migrationBuilder.DropColumn(
                name: "device_time_zone",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "device_time_zone_at",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "zone_follows_device",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "email",
                table: "notification_mode_mutes");

            migrationBuilder.DropColumn(
                name: "push",
                table: "notification_mode_mutes");
        }
    }
}
