using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// D486 (DEFAULT, #718): Photo Verified only, beside ID Verified only. Adds mode_filters.photo_verified_only (boolean,
    /// not null, false by default, so existing filters are unchanged). Down drops the column (the choice is lost; nothing
    /// else depends on it).
    /// </summary>
    public partial class PhotoVerifiedOnlyFilter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "photo_verified_only",
                table: "mode_filters",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "photo_verified_only",
                table: "mode_filters");
        }
    }
}
