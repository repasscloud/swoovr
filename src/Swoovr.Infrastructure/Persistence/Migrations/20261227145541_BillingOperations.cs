using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BillingOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "billing_operations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    environment = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    payload = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    provider_reference = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    failure_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_billing_operations", x => x.id);
                    table.CheckConstraint("ck_billing_operations_command", "btrim(kind) <> '' AND btrim(payload) <> '' AND fingerprint ~ '^[0-9a-f]{64}$' AND attempts >= 0");
                    table.CheckConstraint("ck_billing_operations_result", "(state IN ('Applied', 'Rejected')) = (completed_at IS NOT NULL) AND (state = 'Applied') = (provider_reference IS NOT NULL) AND (state = 'Rejected') = (failure_code IS NOT NULL)");
                });

            migrationBuilder.CreateIndex(
                name: "ix_billing_operations_account",
                table: "billing_operations",
                columns: new[] { "account_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_billing_operations_open",
                table: "billing_operations",
                columns: new[] { "account_id", "provider", "environment" },
                unique: true,
                filter: "state IN ('Pending', 'Sent', 'Uncertain')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(BillingGuardSql.OperationsBeforeDown);

            migrationBuilder.DropTable(
                name: "billing_operations");
        }
    }
}
