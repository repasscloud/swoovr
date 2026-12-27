namespace Swoovr.Domain;

/// <summary>One thing a member can buy: a plan for a month or a year, at its price.</summary>
public sealed record PlanPrice(PlanTier Tier, BillingInterval Interval, Money Price)
{
    /// <summary>
    /// Our own name for the price at a provider, which gives its ids there. A changed amount needs a new version, because an
    /// existing subscriber keeps the price they bought.
    /// </summary>
    public string Key => $"swoovr_{Tier.ToString().ToLowerInvariant()}_{(Interval == BillingInterval.Year ? "yearly" : "monthly")}_{Price.Currency.ToLowerInvariant()}_v1";
}

/// <summary>
/// The approved Australian prices (D63; docs/product/pricing, which a check keeps equal to these). Other currencies
/// and the published catalogue come with #791.
/// </summary>
public static class PlanPrices
{
    public static readonly IReadOnlyList<PlanPrice> All =
    [
        new(PlanTier.Plus, BillingInterval.Month, new(7_99, "AUD")), new(PlanTier.Plus, BillingInterval.Year, new(79_99, "AUD")),
        new(PlanTier.Premium, BillingInterval.Month, new(14_99, "AUD")), new(PlanTier.Premium, BillingInterval.Year, new(149_99, "AUD")),
    ];

    public static PlanPrice? Find(PlanTier tier, BillingInterval interval) => All.SingleOrDefault(p => p.Tier == tier && p.Interval == interval);
}
