using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// D472 (#682): Must have and Must not have on profile details. Adds mode_filters.detail_criteria (jsonb, an array,
    /// empty by default, so existing filters are unchanged). Only criteria are stored, never anyone's answers. Down drops the
    /// check and the column (the criteria are lost; nothing else depends on them).
    /// </summary>
    public partial class DetailFilters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "detail_criteria",
                table: "mode_filters",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");

            migrationBuilder.AddCheckConstraint(
                name: "ck_mode_filters_detail_criteria",
                table: "mode_filters",
                sql: "jsonb_typeof(detail_criteria) = 'array'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_mode_filters_detail_criteria",
                table: "mode_filters");

            migrationBuilder.DropColumn(
                name: "detail_criteria",
                table: "mode_filters");
        }
    }
}
