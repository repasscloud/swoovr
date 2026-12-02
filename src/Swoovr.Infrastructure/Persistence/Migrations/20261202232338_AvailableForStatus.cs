using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// D526 (Q210 A, #59): "Available for…". Adds member_availability (one row per member: the modes it shows in, the choice,
    /// the time zone its end was worked out in, the end and when it was set; cascade on account delete; indexed by end for
    /// the sweep) and mode_filters.available_now (boolean, not null, false by default, so existing filters are unchanged).
    /// Down drops both (statuses are short-lived; the filter choice is lost).
    /// </summary>
    public partial class AvailableForStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "available_now",
                table: "mode_filters",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "member_availability",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    modes = table.Column<List<string>>(type: "text[]", nullable: false),
                    choice = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    set_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_member_availability", x => x.account_id);
                    table.CheckConstraint("ck_member_availability_modes", "cardinality(modes) >= 1");
                    table.ForeignKey(
                        name: "fk_member_availability_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_member_availability_until",
                table: "member_availability",
                column: "until");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "member_availability");

            migrationBuilder.DropColumn(
                name: "available_now",
                table: "mode_filters");
        }
    }
}
