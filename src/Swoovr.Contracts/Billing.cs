namespace Swoovr.Contracts;

/// <summary>#797 (D568). <c>Id</c> is made by the caller, so sending the same form twice asks once.</summary>
public sealed record RefundAsk(Guid Id, Guid PaymentEntryId, long AmountMinor, string Reason, string CaseNumber, bool Confirm);
public sealed record RefundDecision(string Reason, bool Confirm);
/// <summary><c>AudMinor</c> is null when no exchange rate is known; such a refund always needs approval.</summary>
public sealed record RefundRequestView(Guid Id, Guid AccountId, Guid PaymentEntryId, string Currency, long AmountMinor, string Reason, string CaseNumber,
    long? AudMinor, decimal? AudRate, string RateSource, bool ApprovalNeeded, string State, Guid RequestedBy, DateTimeOffset RequestedAt,
    Guid? DecidedBy, DateTimeOffset? DecidedAt, bool SoleApprover);
public sealed record BillingAuditView(long Id, DateTimeOffset At, Guid ActorAccountId, Guid AccountId, string Action, Guid? RefundRequestId, string Reason, string? CaseNumber,
    string? Before, string After, string? Currency, long? AmountMinor, bool SoleApprover, string? ProviderReference);

/// <summary>
/// D575 (#803): one member's billing for staff. <c>Detailed</c> is true for the Billing role only; Support and Admin get the
/// subscriptions without amounts or provider references, and no customers or entries.
/// </summary>
public sealed record StaffBillingView(Guid AccountId, bool Detailed, IReadOnlyList<StaffSubscriptionView> Subscriptions, IReadOnlyList<StaffCustomerView> Customers, IReadOnlyList<StaffBillingEntryView> Entries);
/// <summary><c>State</c> is "active", "pastDue", "incomplete" or "ended". The last five are null unless the view is detailed.</summary>
public sealed record StaffSubscriptionView(Guid Id, string Provider, string Tier, string State, bool Renews, DateTimeOffset? PaidThrough,
    string? Interval, string? Currency, long? AmountMinor, string? Reference, DateTimeOffset? CreatedAt);
public sealed record StaffCustomerView(string Provider, string Reference);
/// <summary>One line of the ledger: money in is positive, money out negative. <c>Kind</c> is "payment", "refund", "fee", "dispute", "disputeReversal" or "correction".</summary>
public sealed record StaffBillingEntryView(Guid Id, string Kind, DateTimeOffset At, string Currency, long AmountMinor, long TaxMinor, string Provider, string Reference, Guid? OriginalEntryId);
/// <summary>Sent in the body, so an email address never lands in a proxy's log.</summary>
public sealed record StaffBillingSearch(string? Query);
public sealed record StaffBillingFound(Guid AccountId);

/// <summary>
/// D572 (#792): what a member can buy and what they have. <c>CanBuy</c> is false while they have a subscription from any provider, or
/// while checkout isn't available. D574: the answer is the same on the web, iOS and Android, so each app can say who bills the member.
/// There is normally one subscription; a store can sell a second one without asking us, and then both are listed. <c>HasPortal</c>:
/// Stripe's page has something to show, now or from an earlier plan.
/// </summary>
public sealed record MemberBillingView(bool CanBuy, IReadOnlyList<PlanOffer> Plans, IReadOnlyList<MemberSubscriptionView> Subscriptions, bool HasPortal);
public sealed record PlanOffer(string Tier, string Interval, string Currency, long AmountMinor);
/// <summary>
/// <c>State</c> is "active" or "pastDue"; the plan itself comes from <see cref="PlanView"/>. <c>Provider</c> is "stripe", "apple" or
/// "google". <c>ManageUrl</c> is the store's own page; null for Stripe, where the portal route makes one.
/// </summary>
public sealed record MemberSubscriptionView(string Tier, string Interval, string Currency, long AmountMinor, string State, bool Renews, DateTimeOffset? PaidThrough,
    string Provider, string? ManageUrl);
/// <summary><c>BesideComplimentary</c>: the member agreed to pay now while a lower complimentary plan is still running (B107).</summary>
public sealed record CheckoutRequest(string Tier, string Interval, bool BesideComplimentary = false);
public sealed record CheckoutStarted(string ClientSecret, string PublishableKey);
/// <summary><c>State</c> is "paid", "pending", "open" or "expired".</summary>
public sealed record CheckoutResult(string State);
public sealed record BillingPortalLink(string Url);

public static class BillingProblems
{
    public const string AlreadySubscribed = "billing-already-subscribed", PaymentPending = "billing-payment-pending", Complimentary = "billing-complimentary",
        ComplimentaryLower = "billing-complimentary-lower", Unavailable = "billing-unavailable", NothingToManage = "billing-nothing-to-manage", InvalidPlan = "billing-invalid-plan";
}
