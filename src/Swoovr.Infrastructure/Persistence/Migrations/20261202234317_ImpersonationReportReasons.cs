using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ImpersonationReportReasons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "report_categories",
                keyColumn: "id",
                keyValue: "fake",
                columns: new[] { "label", "sort_order" },
                values: new object[] { "Fake profile", 20 });

            migrationBuilder.UpdateData(
                table: "report_categories",
                keyColumn: "id",
                keyValue: "inappropriate",
                column: "sort_order",
                value: 22);

            migrationBuilder.UpdateData(
                table: "report_categories",
                keyColumn: "id",
                keyValue: "other",
                column: "sort_order",
                value: 23);

            migrationBuilder.UpdateData(
                table: "report_categories",
                keyColumn: "id",
                keyValue: "spam",
                column: "sort_order",
                value: 21);

            migrationBuilder.InsertData(
                table: "report_categories",
                columns: new[] { "id", "available", "label", "priority", "serious", "sort_order" },
                values: new object[,]
                {
                    { "impersonating-me", true, "Pretending to be me", "High", false, 17 },
                    { "impersonating-other", true, "Pretending to be someone else or a public figure", "Normal", false, 19 },
                    { "my-photos", true, "Using my photos", "High", false, 18 }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "report_categories",
                keyColumn: "id",
                keyValue: "impersonating-me");

            migrationBuilder.DeleteData(
                table: "report_categories",
                keyColumn: "id",
                keyValue: "impersonating-other");

            migrationBuilder.DeleteData(
                table: "report_categories",
                keyColumn: "id",
                keyValue: "my-photos");

            migrationBuilder.UpdateData(
                table: "report_categories",
                keyColumn: "id",
                keyValue: "fake",
                columns: new[] { "label", "sort_order" },
                values: new object[] { "Fake profile or impersonation", 7 });

            migrationBuilder.UpdateData(
                table: "report_categories",
                keyColumn: "id",
                keyValue: "inappropriate",
                column: "sort_order",
                value: 9);

            migrationBuilder.UpdateData(
                table: "report_categories",
                keyColumn: "id",
                keyValue: "other",
                column: "sort_order",
                value: 10);

            migrationBuilder.UpdateData(
                table: "report_categories",
                keyColumn: "id",
                keyValue: "spam",
                column: "sort_order",
                value: 8);
        }
    }
}
