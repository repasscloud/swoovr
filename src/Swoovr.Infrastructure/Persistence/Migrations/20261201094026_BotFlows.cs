using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BotFlows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bot_flows",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    mode_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bot_flows", x => x.id);
                    table.ForeignKey(
                        name: "fk_bot_flows_connection_modes_mode_id",
                        column: x => x.mode_id,
                        principalTable: "connection_modes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "bot_flow_assignments",
                columns: table => new
                {
                    bot_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mode_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    flow_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assigned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    assigned_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bot_flow_assignments", x => new { x.bot_account_id, x.mode_id });
                    table.ForeignKey(
                        name: "fk_bot_flow_assignments_accounts_bot_account_id",
                        column: x => x.bot_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bot_flow_assignments_bot_flows_flow_id",
                        column: x => x.flow_id,
                        principalTable: "bot_flows",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "bot_flow_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    flow_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    graph = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    published_by = table.Column<Guid>(type: "uuid", nullable: true),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    seed_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bot_flow_versions", x => x.id);
                    table.ForeignKey(
                        name: "fk_bot_flow_versions_bot_flows_flow_id",
                        column: x => x.flow_id,
                        principalTable: "bot_flows",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bot_flow_assignments_flow_id",
                table: "bot_flow_assignments",
                column: "flow_id");

            migrationBuilder.CreateIndex(
                name: "ix_bot_flow_versions_flow_id_number",
                table: "bot_flow_versions",
                columns: new[] { "flow_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bot_flow_versions_one_draft",
                table: "bot_flow_versions",
                column: "flow_id",
                unique: true,
                filter: "status = 'Draft'");

            migrationBuilder.CreateIndex(
                name: "ix_bot_flow_versions_one_published",
                table: "bot_flow_versions",
                column: "flow_id",
                unique: true,
                filter: "status = 'Published'");

            migrationBuilder.CreateIndex(
                name: "ix_bot_flows_key",
                table: "bot_flows",
                column: "key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bot_flows_mode_id",
                table: "bot_flows",
                column: "mode_id");
            // D508: a published (or retired) version never changes; only its status moves on, never back to draft.
            migrationBuilder.Sql(@"CREATE FUNCTION bot_flow_versions_immutable() RETURNS trigger AS $$
BEGIN
    IF OLD.status <> 'Draft' AND (NEW.graph IS DISTINCT FROM OLD.graph OR NEW.number <> OLD.number OR NEW.flow_id <> OLD.flow_id OR NEW.status = 'Draft') THEN
        RAISE EXCEPTION 'published bot flow versions are immutable' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END $$ LANGUAGE plpgsql;
CREATE TRIGGER bot_flow_versions_immutable BEFORE UPDATE ON bot_flow_versions FOR EACH ROW EXECUTE FUNCTION bot_flow_versions_immutable();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS bot_flow_versions_immutable ON bot_flow_versions; DROP FUNCTION IF EXISTS bot_flow_versions_immutable();");
            migrationBuilder.DropTable(
                name: "bot_flow_assignments");

            migrationBuilder.DropTable(
                name: "bot_flow_versions");

            migrationBuilder.DropTable(
                name: "bot_flows");
        }
    }
}
