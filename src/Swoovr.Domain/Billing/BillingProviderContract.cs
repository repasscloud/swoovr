using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Swoovr.Domain;

/// <summary>B091: what a provider can do. A command it can't do is refused before anything is saved or sent.</summary>
[Flags]
public enum BillingCapabilities { None = 0, Customers = 1, Renewal = 2, EndNow = 4, Refunds = 8, PartialRefunds = 16 }

/// <summary>
/// One change at a provider. It holds provider ids and amounts only, never a name, email or card detail, because it is
/// stored so that an interrupted operation can be finished. Checkout is separate (<see cref="IBillingCheckout"/>), because starting one changes nothing.
/// </summary>
public abstract record BillingCommand
{
    public abstract string Kind { get; }
    public abstract BillingCapabilities Needs { get; }

    /// <summary>What is stored, always in the same form for the same command.</summary>
    public string Payload() => JsonSerializer.Serialize(this, GetType());

    /// <summary>Tells a true repeat of an operation from a different request that reuses its id.</summary>
    public string Fingerprint() => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Kind + "\n" + Payload())));

    public static BillingCommand Read(string kind, string payload) => (BillingCommand?)(kind switch
    {
        CreateCustomer.Name => JsonSerializer.Deserialize<CreateCustomer>(payload),
        SetRenewal.Name => JsonSerializer.Deserialize<SetRenewal>(payload),
        EndSubscription.Name => JsonSerializer.Deserialize<EndSubscription>(payload),
        RefundPayment.Name => JsonSerializer.Deserialize<RefundPayment>(payload),
        _ => null,
    }) ?? throw new InvalidOperationException("Unknown billing command.");

    protected static string Id(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= FinancialEntry.ReferenceMax ? value
        : throw new ArgumentException("A provider id is required.", nameof(value));
}

/// <summary>B094: a customer record that carries only the account's id.</summary>
public sealed record CreateCustomer(Guid AccountId) : BillingCommand
{
    public const string Name = "create-customer";
    public override string Kind => Name;
    public override BillingCapabilities Needs => BillingCapabilities.Customers;
}

/// <summary>Turns renewal on or off; access already paid for is untouched.</summary>
public sealed record SetRenewal(string SubscriptionId, bool Renews) : BillingCommand
{
    public const string Name = "set-renewal";
    public string SubscriptionId { get; } = Id(SubscriptionId);
    public override string Kind => Name;
    public override BillingCapabilities Needs => BillingCapabilities.Renewal;
}

/// <summary>Ends a subscription at once. It refunds nothing: a refund is its own operation (B108).</summary>
public sealed record EndSubscription(string SubscriptionId) : BillingCommand
{
    public const string Name = "end-subscription";
    public string SubscriptionId { get; } = Id(SubscriptionId);
    public override string Kind => Name;
    public override BillingCapabilities Needs => BillingCapabilities.EndNow;
}

/// <summary>Refunds part or all of one payment. Who may ask, and how much in total, is decided before this (#797, #798).</summary>
public sealed record RefundPayment(string PaymentReference, long AmountMinor, string Currency, bool Full) : BillingCommand
{
    public const string Name = "refund-payment";
    public string PaymentReference { get; } = Id(PaymentReference);
    public long AmountMinor { get; } = new Money(AmountMinor, Currency).Minor > 0 ? AmountMinor : throw new ArgumentException("A refund is more than nothing.", nameof(AmountMinor));
    public override string Kind => Name;
    public override BillingCapabilities Needs => BillingCapabilities.Refunds | (Full ? BillingCapabilities.None : BillingCapabilities.PartialRefunds);
}

/// <summary>What a provider says about an earlier command. Only a certain answer may be Done or NeverHappened.</summary>
public enum ProviderAnswer { Unknown, NeverHappened, Done }

public sealed record ProviderFinding(ProviderAnswer Answer, string? Reference = null);

/// <summary>A provider's current view of a subscription, read when events disagree or arrive out of order (B098).</summary>
public sealed record ProviderSubscription(string Id, string CustomerId, string State, BillingState Billing, bool Renews, DateTimeOffset StartedAt, DateTimeOffset? EndedAt,
    string PriceId, PlanPrice? Plan, IReadOnlyList<ProviderInvoicePayment> Payments)
{
    /// <summary>The latest end among the periods whose invoices are paid. Null when none is.</summary>
    public DateTimeOffset? PaidThrough { get; init; }
}

/// <summary>Money received for an invoice. The reference is the id refunds and disputes name.</summary>
public sealed record ProviderInvoicePayment(string Reference, Money Amount, Money Tax, Money Discount, DateTimeOffset PaidAt);

/// <summary>One payment, with everything that has gone back since. Amounts are positive.</summary>
public sealed record ProviderPayment(string Reference, string CustomerId, Settlement? Settlement, IReadOnlyList<ProviderRefund> Refunds, IReadOnlyList<ProviderDispute> Disputes);
public sealed record ProviderRefund(string Reference, Money Amount, DateTimeOffset At);
/// <summary>A dispute that took the money. Returned is true once it was won.</summary>
public sealed record ProviderDispute(string Reference, Money Amount, DateTimeOffset At, bool Returned);

/// <summary>What an event is about: a subscription, a payment, or neither when it isn't one of ours to handle.</summary>
public sealed record ProviderSubject(string? SubscriptionId = null, string? PaymentReference = null);

/// <summary>
/// The provider refused, for certain: nothing changed there. The code is the provider's short reason, never its message.
/// Any other failure (a timeout, a lost connection, an unreadable answer) leaves the result unknown.
/// </summary>
public sealed class BillingRefusedException(string code) : Exception("The billing provider refused: " + code)
{
    public string Code { get; } = code;
}

/// <summary>
/// B091: a payment provider in one environment. Stripe comes first (#792); each implementation says what it can do.
/// Implementations must pass the key on so that a repeat with the same key can't apply twice.
/// </summary>
public interface IBillingProvider
{
    BillingProvider Provider { get; }
    BillingEnvironment Environment { get; }
    BillingCapabilities Capabilities { get; }
    /// <summary>Carries out the command and returns the provider's id for the result. Throws <see cref="BillingRefusedException"/> only when nothing changed.</summary>
    Task<string> ExecuteAsync(BillingCommand command, string key, CancellationToken cancellationToken);
    /// <summary>Finds out whether an earlier command with this key took effect.</summary>
    Task<ProviderFinding> FindAsync(BillingCommand command, string key, CancellationToken cancellationToken);
    Task<ProviderSubscription?> SubscriptionAsync(string id, CancellationToken cancellationToken);
    Task<ProviderPayment?> PaymentAsync(string reference, CancellationToken cancellationToken);
    /// <summary>Finds what an event's object belongs to by asking the provider, never from the event's own text.</summary>
    Task<ProviderSubject> SubjectAsync(string eventType, string objectId, CancellationToken cancellationToken);
}
