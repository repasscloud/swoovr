using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RefundRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "billing_refund_requests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    payment_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    amount_minor = table.Column<long>(type: "bigint", nullable: false),
                    reason = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    case_number = table.Column<string>(type: "character varying(18)", maxLength: 18, nullable: false),
                    aud_minor = table.Column<long>(type: "bigint", nullable: true),
                    aud_rate = table.Column<decimal>(type: "numeric(24,12)", precision: 24, scale: 12, nullable: true),
                    rate_source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    approval_needed = table.Column<bool>(type: "boolean", nullable: false),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sole_approver = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_billing_refund_requests", x => x.id);
                    table.CheckConstraint("ck_billing_refund_requests_amount", "amount_minor > 0 AND currency ~ '^[A-Z]{3}$' AND case_number ~ '^[0-9]{1,18}$' AND btrim(reason) <> ''");
                    table.CheckConstraint("ck_billing_refund_requests_decision", "(decided_by IS NULL) = (decided_at IS NULL) AND (state <> 'AwaitingApproval' OR (approval_needed AND decided_by IS NULL)) AND (state NOT IN ('Rejected', 'Withdrawn') OR decided_by IS NOT NULL) AND (state <> 'Approved' OR (decided_by IS NOT NULL) = approval_needed)");
                    table.CheckConstraint("ck_billing_refund_requests_rate", "(aud_minor IS NULL) = (aud_rate IS NULL) AND (aud_minor IS NULL) = (rate_source = 'Unknown') AND (aud_minor IS NOT NULL OR approval_needed)");
                    table.CheckConstraint("ck_billing_refund_requests_separate", "state NOT IN ('Approved', 'Rejected') OR decided_by IS NULL OR (decided_by = requested_by) = sole_approver");
                    table.ForeignKey(
                        name: "fk_billing_refund_requests_payment",
                        columns: x => new { x.payment_entry_id, x.customer_id },
                        principalTable: "billing_entries",
                        principalColumns: new[] { "id", "customer_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "billing_audit",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    actor_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    refund_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    case_number = table.Column<string>(type: "character varying(18)", maxLength: 18, nullable: true),
                    before = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    after = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    amount_minor = table.Column<long>(type: "bigint", nullable: true),
                    sole_approver = table.Column<bool>(type: "boolean", nullable: false),
                    provider_reference = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_billing_audit", x => x.id);
                    table.CheckConstraint("ck_billing_audit_entry", "btrim(action) <> '' AND btrim(reason) <> '' AND btrim(after) <> '' AND (amount_minor IS NULL) = (currency IS NULL)");
                    table.ForeignKey(
                        name: "fk_billing_audit_request",
                        column: x => x.refund_request_id,
                        principalTable: "billing_refund_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_billing_audit_account",
                table: "billing_audit",
                columns: new[] { "account_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_billing_audit_request",
                table: "billing_audit",
                column: "refund_request_id");

            migrationBuilder.CreateIndex(
                name: "ix_billing_refund_requests_account",
                table: "billing_refund_requests",
                columns: new[] { "account_id", "requested_at" });

            migrationBuilder.CreateIndex(
                name: "ix_billing_refund_requests_payment",
                table: "billing_refund_requests",
                columns: new[] { "payment_entry_id", "customer_id" });

            migrationBuilder.CreateIndex(
                name: "ix_billing_refund_requests_state",
                table: "billing_refund_requests",
                columns: new[] { "state", "requested_at" });

            migrationBuilder.Sql(BillingGuardSql.AuditUp);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(BillingGuardSql.AuditBeforeDown);

            migrationBuilder.DropTable(
                name: "billing_audit");

            migrationBuilder.DropTable(
                name: "billing_refund_requests");
        }
    }
}
