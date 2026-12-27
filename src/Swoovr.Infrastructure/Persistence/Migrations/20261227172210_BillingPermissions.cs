using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BillingPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "billing_permissions",
                table: "role_grants",
                type: "character varying(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_role_grants_billing",
                table: "role_grants",
                sql: "billing_permissions IS NULL OR role = 'Billing'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_role_grants_billing",
                table: "role_grants");

            migrationBuilder.DropColumn(
                name: "billing_permissions",
                table: "role_grants");
        }
    }
}
