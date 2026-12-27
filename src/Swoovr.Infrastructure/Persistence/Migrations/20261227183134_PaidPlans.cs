using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PaidPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "billing_subscription_id",
                table: "entitlements",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_entitlements_billing_subscription_id",
                table: "entitlements",
                column: "billing_subscription_id",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_entitlements_paid",
                table: "entitlements",
                sql: "(source = 'Paid') = (billing_subscription_id IS NOT NULL) AND (source <> 'Paid' OR ends_at IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_entitlements_billing_subscription_id",
                table: "entitlements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_entitlements_paid",
                table: "entitlements");

            migrationBuilder.DropColumn(
                name: "billing_subscription_id",
                table: "entitlements");
        }
    }
}
