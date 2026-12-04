using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ActivityFilters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "activity",
                table: "mode_filters",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "active_on",
                table: "member_profiles",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "activity_filters",
                table: "member_profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "show_recent_activity",
                table: "member_profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "activity",
                table: "mode_filters");

            migrationBuilder.DropColumn(
                name: "active_on",
                table: "member_profiles");

            migrationBuilder.DropColumn(
                name: "activity_filters",
                table: "member_profiles");

            migrationBuilder.DropColumn(
                name: "show_recent_activity",
                table: "member_profiles");
        }
    }
}
