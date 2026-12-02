using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PlaceOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "venue_organisations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    name_key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_venue_organisations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "place_claims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    place_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organisation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reference = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ended_by = table.Column<Guid>(type: "uuid", nullable: true),
                    end_reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_place_claims", x => x.id);
                    table.ForeignKey(
                        name: "fk_place_claims_swoovr_places_place_id",
                        column: x => x.place_id,
                        principalTable: "swoovr_places",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_place_claims_venue_organisations_organisation_id",
                        column: x => x.organisation_id,
                        principalTable: "venue_organisations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_place_claims_one_owner",
                table: "place_claims",
                column: "place_id",
                unique: true,
                filter: "status = 'Approved'");

            migrationBuilder.CreateIndex(
                name: "ix_place_claims_one_pending",
                table: "place_claims",
                columns: new[] { "place_id", "organisation_id" },
                unique: true,
                filter: "status = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "ix_place_claims_organisation_id_status",
                table: "place_claims",
                columns: new[] { "organisation_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_venue_organisations_name_key",
                table: "venue_organisations",
                column: "name_key",
                unique: true);

            // D531 (issue 826): existing places stay unclaimed. Nothing set D491's claimed_by_venue_id hook before this slice, and
            // only an approved claim may set ownership now, so a stray value or a "Claimed" status without one is cleared (both
            // expected to touch no rows). Not reversed by Down: there is no approved claim to restore.
            migrationBuilder.Sql("UPDATE swoovr_places SET status = 'Listed' WHERE status = 'Claimed';");
            migrationBuilder.Sql("UPDATE swoovr_places SET claimed_by_venue_id = NULL WHERE claimed_by_venue_id IS NOT NULL;");

            migrationBuilder.AddForeignKey(
                name: "fk_swoovr_places_venue_organisations_claimed_by_venue_id",
                table: "swoovr_places",
                column: "claimed_by_venue_id",
                principalTable: "venue_organisations",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_swoovr_places_venue_organisations_claimed_by_venue_id",
                table: "swoovr_places");

            migrationBuilder.DropTable(
                name: "place_claims");

            migrationBuilder.DropTable(
                name: "venue_organisations");
        }
    }
}
