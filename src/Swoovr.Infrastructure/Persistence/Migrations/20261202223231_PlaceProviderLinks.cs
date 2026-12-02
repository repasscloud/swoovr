using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PlaceProviderLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "field_sources",
                table: "swoovr_places",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "google_place_id",
                table: "swoovr_places",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_check_outcome",
                table: "swoovr_places",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_checked_at",
                table: "swoovr_places",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "swoovr_places",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.CreateIndex(
                name: "ix_swoovr_places_google_place_id",
                table: "swoovr_places",
                column: "google_place_id",
                unique: true,
                filter: "google_place_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_swoovr_places_google_place_id",
                table: "swoovr_places");

            migrationBuilder.DropColumn(
                name: "field_sources",
                table: "swoovr_places");

            migrationBuilder.DropColumn(
                name: "google_place_id",
                table: "swoovr_places");

            migrationBuilder.DropColumn(
                name: "last_check_outcome",
                table: "swoovr_places");

            migrationBuilder.DropColumn(
                name: "last_checked_at",
                table: "swoovr_places");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "swoovr_places");
        }
    }
}
