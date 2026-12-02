using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PlaceDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "dependent_locality",
                table: "swoovr_places",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "opening_hours",
                table: "swoovr_places",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "phone_area_code",
                table: "swoovr_places",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "phone_country_code",
                table: "swoovr_places",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "phone_e164",
                table: "swoovr_places",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "phone_extension",
                table: "swoovr_places",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "phone_subscriber",
                table: "swoovr_places",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "price_level",
                table: "swoovr_places",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "region_name",
                table: "swoovr_places",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "time_zone",
                table: "swoovr_places",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "dependent_locality",
                table: "swoovr_places");

            migrationBuilder.DropColumn(
                name: "opening_hours",
                table: "swoovr_places");

            migrationBuilder.DropColumn(
                name: "phone_area_code",
                table: "swoovr_places");

            migrationBuilder.DropColumn(
                name: "phone_country_code",
                table: "swoovr_places");

            migrationBuilder.DropColumn(
                name: "phone_e164",
                table: "swoovr_places");

            migrationBuilder.DropColumn(
                name: "phone_extension",
                table: "swoovr_places");

            migrationBuilder.DropColumn(
                name: "phone_subscriber",
                table: "swoovr_places");

            migrationBuilder.DropColumn(
                name: "price_level",
                table: "swoovr_places");

            migrationBuilder.DropColumn(
                name: "region_name",
                table: "swoovr_places");

            migrationBuilder.DropColumn(
                name: "time_zone",
                table: "swoovr_places");
        }
    }
}
