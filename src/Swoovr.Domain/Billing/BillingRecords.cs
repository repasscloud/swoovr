namespace Swoovr.Domain;

/// <summary>Who takes the payment (B091). Only Stripe is connected; nothing writes Apple or Google records until #810 and #811 (D574).</summary>
public enum BillingProvider { Stripe, Apple, Google }

/// <summary>D574 (B031): a store's subscriptions are changed and cancelled in the store only, on any device signed in to that store account.</summary>
public static class BillingStores
{
    /// <summary>Each store's own page for the person's subscriptions. Null for Stripe, whose page is made for each visit.</summary>
    public static string? ManageUrl(BillingProvider provider) => provider switch
    {
        BillingProvider.Apple => "https://apps.apple.com/account/subscriptions",
        BillingProvider.Google => "https://play.google.com/store/account/subscriptions",
        _ => null,
    };
}

/// <summary>B113: a provider's test and live sides are separate worlds; no record may refer across them.</summary>
public enum BillingEnvironment { Test, Live }

public enum BillingInterval { Month, Year }

/// <summary>
/// B101: Swoovr's own reading of a subscription, whatever words the provider uses. DEFAULT: Incomplete (first payment not
/// confirmed), Active, PastDue (a renewal failed; the 7-day grace of B001 is worked out in #794) and Ended.
/// </summary>
public enum BillingState { Incomplete, Active, PastDue, Ended }

/// <summary>
/// B094: one member's customer record at one provider and environment. It holds ids only: no name, email or card detail.
/// The account id is kept without a foreign key, because a deleted account's row is removed after two years (D170) while
/// financial records stay longer (B115; the period is for the legal review, #807).
/// </summary>
public sealed class BillingCustomer
{
    public Guid Id { get; init; }
    public Guid AccountId { get; init; }
    public BillingProvider Provider { get; init; }
    public BillingEnvironment Environment { get; init; }
    public string ProviderCustomerId { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>
/// B101: the current picture of one paid subscription. The provider's raw state, Swoovr's reading of it, whether it renews
/// and how long it is paid for are separate facts. It never grants a plan by itself: features ask the entitlement service
/// (D151), which paid subscriptions join in #795.
/// </summary>
public sealed class BillingSubscription
{
    public Guid Id { get; init; }
    public Guid CustomerId { get; init; }
    public Guid AccountId { get; init; }
    public BillingProvider Provider { get; init; }
    public BillingEnvironment Environment { get; init; }
    public string ProviderSubscriptionId { get; init; } = "";
    public string ProviderPriceId { get; set; } = "";
    public PlanTier Tier { get; set; }
    public BillingInterval Interval { get; set; }
    public string Currency { get; set; } = "";
    /// <summary>The full price of one period in minor units, before any discount.</summary>
    public long PriceMinor { get; set; }
    /// <summary>The provider's own word for the state, unchanged.</summary>
    public string ProviderState { get; set; } = "";
    public BillingState State { get; set; }
    public bool Renews { get; set; }
    public DateTimeOffset? PaidThrough { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>PostgreSQL's xmin: a change based on a stale read is refused.</summary>
    public uint Revision { get; set; }
}
