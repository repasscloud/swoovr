using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// D536 (DEFAULT, #834): Hide people I've declined, per mode. Adds mode_filters.hide_declined (boolean, not null, false by
    /// default, so existing filters are unchanged). Down drops the column (the choice is lost; nothing else depends on it).
    /// </summary>
    public partial class HideDeclinedFilter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "hide_declined",
                table: "mode_filters",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "hide_declined",
                table: "mode_filters");
        }
    }
}
