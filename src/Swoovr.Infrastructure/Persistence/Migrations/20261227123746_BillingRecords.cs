using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BillingRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "billing_customers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    environment = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    provider_customer_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_billing_customers", x => x.id);
                    table.UniqueConstraint("ak_billing_customers_owner", x => new { x.id, x.account_id, x.provider, x.environment });
                    table.CheckConstraint("ck_billing_customers_reference", "btrim(provider_customer_id) <> ''");
                });

            migrationBuilder.CreateTable(
                name: "billing_subscriptions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    environment = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    provider_subscription_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    provider_price_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    tier = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    interval = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    price_minor = table.Column<long>(type: "bigint", nullable: false),
                    provider_state = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    renews = table.Column<bool>(type: "boolean", nullable: false),
                    paid_through = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_billing_subscriptions", x => x.id);
                    table.UniqueConstraint("ak_billing_subscriptions_customer", x => new { x.id, x.customer_id });
                    table.CheckConstraint("ck_billing_subscriptions_price", "price_minor >= 0 AND currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_billing_subscriptions_reference", "btrim(provider_subscription_id) <> '' AND btrim(provider_price_id) <> '' AND btrim(provider_state) <> ''");
                    table.CheckConstraint("ck_billing_subscriptions_tier", "tier <> 'Free'");
                    table.ForeignKey(
                        name: "fk_billing_subscriptions_customer",
                        columns: x => new { x.customer_id, x.account_id, x.provider, x.environment },
                        principalTable: "billing_customers",
                        principalColumns: new[] { "id", "account_id", "provider", "environment" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "billing_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    environment = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    original_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    provider_reference = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    amount_minor = table.Column<long>(type: "bigint", nullable: false),
                    tax_minor = table.Column<long>(type: "bigint", nullable: false),
                    discount_minor = table.Column<long>(type: "bigint", nullable: false),
                    settlement_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    settlement_minor = table.Column<long>(type: "bigint", nullable: true),
                    settlement_rate = table.Column<decimal>(type: "numeric(24,12)", precision: 24, scale: 12, nullable: true),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_billing_entries", x => x.id);
                    table.UniqueConstraint("ak_billing_entries_customer", x => new { x.id, x.customer_id });
                    table.CheckConstraint("ck_billing_entries_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_billing_entries_link", "(kind = 'Payment') = (original_entry_id IS NULL)");
                    table.CheckConstraint("ck_billing_entries_parts", "abs(tax_minor) <= abs(amount_minor) AND (tax_minor = 0 OR (tax_minor > 0) = (amount_minor > 0)) AND discount_minor >= 0 AND (discount_minor = 0 OR kind = 'Payment')");
                    table.CheckConstraint("ck_billing_entries_reference", "btrim(provider_reference) <> ''");
                    table.CheckConstraint("ck_billing_entries_settlement", "num_nonnulls(settlement_currency, settlement_minor, settlement_rate) IN (0, 3) AND (settlement_currency IS NULL OR settlement_currency ~ '^[A-Z]{3}$') AND (settlement_rate IS NULL OR settlement_rate > 0)");
                    table.CheckConstraint("ck_billing_entries_sign", "amount_minor <> 0 AND (kind = 'Correction' OR (amount_minor > 0) = (kind IN ('Payment', 'DisputeReversal')))");
                    table.ForeignKey(
                        name: "fk_billing_entries_customer",
                        columns: x => new { x.customer_id, x.account_id, x.provider, x.environment },
                        principalTable: "billing_customers",
                        principalColumns: new[] { "id", "account_id", "provider", "environment" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_billing_entries_original",
                        columns: x => new { x.original_entry_id, x.customer_id },
                        principalTable: "billing_entries",
                        principalColumns: new[] { "id", "customer_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_billing_entries_subscription",
                        columns: x => new { x.subscription_id, x.customer_id },
                        principalTable: "billing_subscriptions",
                        principalColumns: new[] { "id", "customer_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_billing_customers_account",
                table: "billing_customers",
                columns: new[] { "provider", "environment", "account_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_billing_customers_provider",
                table: "billing_customers",
                columns: new[] { "provider", "environment", "provider_customer_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_billing_entries_account",
                table: "billing_entries",
                columns: new[] { "account_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_billing_entries_customer",
                table: "billing_entries",
                columns: new[] { "customer_id", "account_id", "provider", "environment" });

            migrationBuilder.CreateIndex(
                name: "ix_billing_entries_original",
                table: "billing_entries",
                columns: new[] { "original_entry_id", "customer_id" });

            migrationBuilder.CreateIndex(
                name: "ix_billing_entries_provider",
                table: "billing_entries",
                columns: new[] { "provider", "environment", "kind", "provider_reference" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_billing_entries_subscription",
                table: "billing_entries",
                columns: new[] { "subscription_id", "customer_id" });

            migrationBuilder.CreateIndex(
                name: "ix_billing_subscriptions_current",
                table: "billing_subscriptions",
                column: "customer_id",
                unique: true,
                filter: "state IN ('Active', 'PastDue')");

            migrationBuilder.CreateIndex(
                name: "ix_billing_subscriptions_customer",
                table: "billing_subscriptions",
                columns: new[] { "customer_id", "account_id", "provider", "environment" });

            migrationBuilder.CreateIndex(
                name: "ix_billing_subscriptions_provider",
                table: "billing_subscriptions",
                columns: new[] { "provider", "environment", "provider_subscription_id" },
                unique: true);

            migrationBuilder.Sql(BillingGuardSql.Up);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(BillingGuardSql.BeforeDown);

            migrationBuilder.DropTable(
                name: "billing_entries");

            migrationBuilder.DropTable(
                name: "billing_subscriptions");

            migrationBuilder.DropTable(
                name: "billing_customers");

            migrationBuilder.Sql(BillingGuardSql.AfterDown);
        }
    }
}
