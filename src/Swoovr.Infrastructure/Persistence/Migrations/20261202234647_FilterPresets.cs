using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FilterPresets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "filter_presets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mode_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    slot = table.Column<int>(type: "integer", nullable: false),
                    snapshot = table.Column<string>(type: "jsonb", nullable: false),
                    schema_version = table.Column<int>(type: "integer", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_filter_presets", x => x.id);
                    table.CheckConstraint("ck_filter_presets_revision", "revision >= 1");
                    table.CheckConstraint("ck_filter_presets_slot", "slot >= 1 AND slot <= 5");
                    table.CheckConstraint("ck_filter_presets_snapshot", "jsonb_typeof(snapshot) = 'object'");
                    table.ForeignKey(
                        name: "fk_filter_presets_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_filter_presets_connection_modes_mode_id",
                        column: x => x.mode_id,
                        principalTable: "connection_modes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_filter_presets_account_id_mode_id_name_key",
                table: "filter_presets",
                columns: new[] { "account_id", "mode_id", "name_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_filter_presets_account_id_mode_id_slot",
                table: "filter_presets",
                columns: new[] { "account_id", "mode_id", "slot" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_filter_presets_mode_id",
                table: "filter_presets",
                column: "mode_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "filter_presets");
        }
    }
}
