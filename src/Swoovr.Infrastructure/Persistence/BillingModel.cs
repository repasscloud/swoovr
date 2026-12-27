using Microsoft.EntityFrameworkCore;
using Swoovr.Domain;

namespace Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 790 (D564; B092, B093, B101, B113): billing customers, subscriptions and the ledger. The keys between them carry the
/// account, provider and environment, so a test record can never refer to a live one or to another member's. None has a
/// foreign key to accounts: a deleted account's row is removed after two years (D170), and these records outlive it.
/// </summary>
internal static class BillingModel
{
    public static void AddBilling(this ModelBuilder model)
    {
        model.Entity<BillingCustomer>(customer =>
        {
            customer.ToTable("billing_customers", t => t.HasCheckConstraint("ck_billing_customers_reference", "btrim(provider_customer_id) <> ''"));
            customer.Property(c => c.ProviderCustomerId).HasMaxLength(FinancialEntry.ReferenceMax);
            customer.HasAlternateKey(c => new { c.Id, c.AccountId, c.Provider, c.Environment }).HasName("ak_billing_customers_owner");
            customer.HasIndex(c => new { c.Provider, c.Environment, c.AccountId }).IsUnique().HasDatabaseName("ix_billing_customers_account");
            customer.HasIndex(c => new { c.Provider, c.Environment, c.ProviderCustomerId }).IsUnique().HasDatabaseName("ix_billing_customers_provider");
        });
        model.Entity<BillingSubscription>(subscription =>
        {
            subscription.ToTable("billing_subscriptions", t =>
            {
                t.HasCheckConstraint("ck_billing_subscriptions_reference", "btrim(provider_subscription_id) <> '' AND btrim(provider_price_id) <> '' AND btrim(provider_state) <> ''");
                t.HasCheckConstraint("ck_billing_subscriptions_price", "price_minor >= 0 AND currency ~ '^[A-Z]{3}$'");
                t.HasCheckConstraint("ck_billing_subscriptions_tier", "tier <> 'Free'");
            });
            subscription.Property(s => s.ProviderSubscriptionId).HasMaxLength(FinancialEntry.ReferenceMax);
            subscription.Property(s => s.ProviderPriceId).HasMaxLength(FinancialEntry.ReferenceMax);
            subscription.Property(s => s.ProviderState).HasMaxLength(64);
            subscription.Property(s => s.Currency).HasMaxLength(3);
            subscription.Property(s => s.Revision).IsRowVersion().HasColumnName("xmin");
            subscription.HasAlternateKey(s => new { s.Id, s.CustomerId }).HasName("ak_billing_subscriptions_customer");
            subscription.HasOne<BillingCustomer>().WithMany().HasForeignKey(s => new { s.CustomerId, s.AccountId, s.Provider, s.Environment })
                .HasPrincipalKey(c => new { c.Id, c.AccountId, c.Provider, c.Environment }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_billing_subscriptions_customer");
            subscription.HasIndex(s => new { s.CustomerId, s.AccountId, s.Provider, s.Environment }).HasDatabaseName("ix_billing_subscriptions_customer");
            subscription.HasIndex(s => new { s.Provider, s.Environment, s.ProviderSubscriptionId }).IsUnique().HasDatabaseName("ix_billing_subscriptions_provider");
            // One current subscription at a time. Unfinished checkouts and ended ones don't count.
            subscription.HasIndex(s => s.CustomerId).IsUnique().HasFilter("state IN ('Active', 'PastDue')").HasDatabaseName("ix_billing_subscriptions_current");
        });
        model.Entity<BillingOperation>(operation =>
        {
            operation.ToTable("billing_operations", t =>
            {
                t.HasCheckConstraint("ck_billing_operations_command", "btrim(kind) <> '' AND btrim(payload) <> '' AND fingerprint ~ '^[0-9a-f]{64}$' AND attempts >= 0");
                t.HasCheckConstraint("ck_billing_operations_result", "(state IN ('Applied', 'Rejected')) = (completed_at IS NOT NULL) AND (state = 'Applied') = (provider_reference IS NOT NULL) AND (state = 'Rejected') = (failure_code IS NOT NULL)");
            });
            operation.Property(o => o.Kind).HasMaxLength(32);
            operation.Property(o => o.Payload).HasMaxLength(BillingOperation.PayloadMax);
            operation.Property(o => o.Fingerprint).HasMaxLength(64);
            operation.Property(o => o.ProviderReference).HasMaxLength(FinancialEntry.ReferenceMax);
            operation.Property(o => o.FailureCode).HasMaxLength(BillingOperation.CodeMax);
            operation.Property(o => o.Revision).IsRowVersion().HasColumnName("xmin");
            operation.Ignore(o => o.Key);
            operation.Ignore(o => o.Open);
            // B105: one unfinished operation per account, whatever the application believes.
            operation.HasIndex(o => new { o.AccountId, o.Provider, o.Environment }).IsUnique().HasFilter("state IN ('Pending', 'Sent', 'Uncertain')").HasDatabaseName("ix_billing_operations_open");
            operation.HasIndex(o => new { o.AccountId, o.CreatedAt }).HasDatabaseName("ix_billing_operations_account");
        });
        model.Entity<FinancialEntry>(entry =>
        {
            entry.ToTable("billing_entries", t =>
            {
                t.HasCheckConstraint("ck_billing_entries_reference", "btrim(provider_reference) <> ''");
                t.HasCheckConstraint("ck_billing_entries_currency", "currency ~ '^[A-Z]{3}$'");
                t.HasCheckConstraint("ck_billing_entries_link", "(kind = 'Payment') = (original_entry_id IS NULL)");
                t.HasCheckConstraint("ck_billing_entries_sign", "amount_minor <> 0 AND (kind = 'Correction' OR (amount_minor > 0) = (kind IN ('Payment', 'DisputeReversal')))");
                t.HasCheckConstraint("ck_billing_entries_parts", "abs(tax_minor) <= abs(amount_minor) AND (tax_minor = 0 OR (tax_minor > 0) = (amount_minor > 0)) AND discount_minor >= 0 AND (discount_minor = 0 OR kind = 'Payment')");
                t.HasCheckConstraint("ck_billing_entries_settlement", "num_nonnulls(settlement_currency, settlement_minor, settlement_rate) IN (0, 3) AND (settlement_currency IS NULL OR settlement_currency ~ '^[A-Z]{3}$') AND (settlement_rate IS NULL OR settlement_rate > 0)");
            });
            entry.Property(e => e.ProviderReference).HasMaxLength(FinancialEntry.ReferenceMax);
            entry.Property(e => e.Currency).HasMaxLength(3);
            entry.Property(e => e.SettlementCurrency).HasMaxLength(3);
            entry.Property(e => e.SettlementRate).HasPrecision(24, 12);
            entry.HasAlternateKey(e => new { e.Id, e.CustomerId }).HasName("ak_billing_entries_customer");
            entry.HasOne<BillingCustomer>().WithMany().HasForeignKey(e => new { e.CustomerId, e.AccountId, e.Provider, e.Environment })
                .HasPrincipalKey(c => new { c.Id, c.AccountId, c.Provider, c.Environment }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_billing_entries_customer");
            entry.HasOne<BillingSubscription>().WithMany().HasForeignKey(e => new { e.SubscriptionId, e.CustomerId })
                .HasPrincipalKey(s => new { s.Id, s.CustomerId }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_billing_entries_subscription");
            entry.HasOne<FinancialEntry>().WithMany().HasForeignKey(e => new { e.OriginalEntryId, e.CustomerId })
                .HasPrincipalKey(e => new { e.Id, e.CustomerId }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_billing_entries_original");
            entry.HasIndex(e => new { e.CustomerId, e.AccountId, e.Provider, e.Environment }).HasDatabaseName("ix_billing_entries_customer");
            entry.HasIndex(e => new { e.SubscriptionId, e.CustomerId }).HasDatabaseName("ix_billing_entries_subscription");
            entry.HasIndex(e => new { e.OriginalEntryId, e.CustomerId }).HasDatabaseName("ix_billing_entries_original");
            entry.HasIndex(e => new { e.Provider, e.Environment, e.Kind, e.ProviderReference }).IsUnique().HasDatabaseName("ix_billing_entries_provider");
            entry.HasIndex(e => new { e.AccountId, e.OccurredAt }).HasDatabaseName("ix_billing_entries_account");
        });
    }
}
