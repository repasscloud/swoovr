namespace Swoovr.Domain;

/// <summary>What moved the money. Everything but a payment links to the entry it is about.</summary>
public enum FinancialEntryKind { Payment, Refund, Fee, Dispute, DisputeReversal, Correction }

/// <summary>What the provider paid out in Swoovr's own currency, and the rate it used (units of settlement currency per unit charged).</summary>
public sealed record Settlement(Money Amount, decimal Rate);

/// <summary>
/// B093: one line of the financial ledger. It is written once: the database refuses any change or removal, so a refund, a
/// dispute or a mistake is a new entry linked to the original. Amounts are from Swoovr's side: a payment is positive, a
/// refund, fee or dispute negative. It holds ids and amounts only, never a name, an email or free text, and has no foreign
/// key to the account so that it outlives a deleted one (B115; the period is for the legal review, #807).
/// </summary>
public sealed class FinancialEntry
{
    public const int ReferenceMax = 255;

    public Guid Id { get; init; }
    public Guid CustomerId { get; init; }
    public Guid AccountId { get; init; }
    public BillingProvider Provider { get; init; }
    public BillingEnvironment Environment { get; init; }
    public Guid? SubscriptionId { get; init; }
    public FinancialEntryKind Kind { get; init; }
    public Guid? OriginalEntryId { get; init; }
    /// <summary>The provider's id for this movement; one entry per kind and reference.</summary>
    public string ProviderReference { get; init; } = "";
    public string Currency { get; init; } = "";
    /// <summary>What was charged or returned, tax included, after any discount.</summary>
    public long AmountMinor { get; init; }
    /// <summary>The tax inside <see cref="AmountMinor"/>, with the same sign.</summary>
    public long TaxMinor { get; init; }
    /// <summary>The discount already taken off a payment.</summary>
    public long DiscountMinor { get; init; }
    public string? SettlementCurrency { get; init; }
    public long? SettlementMinor { get; init; }
    public decimal? SettlementRate { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
    public DateTimeOffset RecordedAt { get; init; }

    public static FinancialEntry Payment(BillingCustomer customer, BillingSubscription? subscription, Money amount, Money tax, Money discount,
        string providerReference, DateTimeOffset occurredAt, DateTimeOffset now, Settlement? settlement = null)
    {
        if (amount.Minor <= 0) throw new ArgumentException("A payment is more than nothing.", nameof(amount));
        if (discount.Currency != amount.Currency || discount.Minor < 0) throw new ArgumentException("A discount is in the payment's currency and not negative.", nameof(discount));
        if (subscription is not null && subscription.CustomerId != customer.Id) throw new ArgumentException("Another customer's subscription.", nameof(subscription));
        return Create(customer.Id, customer.AccountId, customer.Provider, customer.Environment, subscription?.Id, FinancialEntryKind.Payment, null,
            amount, tax, discount.Minor, providerReference, occurredAt, now, settlement);
    }

    /// <summary>
    /// A refund, fee, dispute, won dispute or correction. One refund can't exceed its payment; the total of several is
    /// checked where refunds are made (#798).
    /// </summary>
    public static FinancialEntry Linked(FinancialEntryKind kind, FinancialEntry original, Money amount, Money tax,
        string providerReference, DateTimeOffset occurredAt, DateTimeOffset now, Settlement? settlement = null)
    {
        var allowed = kind switch
        {
            FinancialEntryKind.Refund or FinancialEntryKind.Dispute => original.Kind == FinancialEntryKind.Payment && amount.Minor < 0,
            FinancialEntryKind.DisputeReversal => original.Kind == FinancialEntryKind.Dispute && amount.Minor > 0,
            FinancialEntryKind.Fee => amount.Minor < 0,
            FinancialEntryKind.Correction => amount.Minor != 0,
            _ => false,
        };
        if (!allowed) throw new ArgumentException("This kind of entry can't be linked to that one with this amount.", nameof(kind));
        if (kind is FinancialEntryKind.Refund or FinancialEntryKind.Dispute or FinancialEntryKind.DisputeReversal
            && (amount.Currency != original.Currency || Math.Abs(amount.Minor) > Math.Abs(original.AmountMinor)))
            throw new ArgumentException("Not in the original's currency, or more than the original.", nameof(amount));
        return Create(original.CustomerId, original.AccountId, original.Provider, original.Environment, original.SubscriptionId, kind, original.Id,
            amount, tax, 0, providerReference, occurredAt, now, settlement);
    }

    private static FinancialEntry Create(Guid customer, Guid account, BillingProvider provider, BillingEnvironment environment, Guid? subscription, FinancialEntryKind kind,
        Guid? original, Money amount, Money tax, long discount, string reference, DateTimeOffset occurredAt, DateTimeOffset now, Settlement? settlement)
    {
        if (tax.Currency != amount.Currency || tax.Minor != 0 && Math.Sign(tax.Minor) != Math.Sign(amount.Minor) || Math.Abs(tax.Minor) > Math.Abs(amount.Minor))
            throw new ArgumentException("Tax is part of the amount.", nameof(tax));
        if (string.IsNullOrWhiteSpace(reference) || reference.Length > ReferenceMax) throw new ArgumentException("A provider reference is required.", nameof(reference));
        if (settlement is not null && settlement.Rate <= 0) throw new ArgumentException("A settlement has a real rate.", nameof(settlement));
        return new()
        {
            Id = Guid.NewGuid(), CustomerId = customer, AccountId = account, Provider = provider, Environment = environment, SubscriptionId = subscription, Kind = kind,
            OriginalEntryId = original, ProviderReference = reference, Currency = amount.Currency, AmountMinor = amount.Minor, TaxMinor = tax.Minor, DiscountMinor = discount,
            SettlementCurrency = settlement?.Amount.Currency, SettlementMinor = settlement?.Amount.Minor, SettlementRate = settlement?.Rate, OccurredAt = occurredAt, RecordedAt = now,
        };
    }
}
