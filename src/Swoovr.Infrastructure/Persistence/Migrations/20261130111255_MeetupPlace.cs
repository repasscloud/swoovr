using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MeetupPlace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "place_address",
                table: "meetups",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "place_id",
                table: "meetups",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_meetups_place_id",
                table: "meetups",
                column: "place_id");

            migrationBuilder.AddForeignKey(
                name: "fk_meetups_swoovr_places_place_id",
                table: "meetups",
                column: "place_id",
                principalTable: "swoovr_places",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_meetups_swoovr_places_place_id",
                table: "meetups");

            migrationBuilder.DropIndex(
                name: "ix_meetups_place_id",
                table: "meetups");

            migrationBuilder.DropColumn(
                name: "place_address",
                table: "meetups");

            migrationBuilder.DropColumn(
                name: "place_id",
                table: "meetups");
        }
    }
}
