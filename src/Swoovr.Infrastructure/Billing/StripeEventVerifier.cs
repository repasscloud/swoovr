using System.Text;
using System.Text.Json;
using Stripe;
using Swoovr.Domain;

namespace Swoovr.Infrastructure.Billing;

/// <summary>
/// D571 (issue 793; B096): Stripe's signature over the exact bytes, no older than five minutes. Only the event's id, type,
/// side and object id are read, so the version Stripe wrote the event in doesn't matter.
/// </summary>
public sealed class StripeEventVerifier(string webhookSecret, BillingEnvironment environment) : IBillingEventVerifier
{
    private const long ToleranceSeconds = 300;
    private static readonly HashSet<string> Kinds =
    [
        "checkout.session.completed", "checkout.session.async_payment_succeeded",
        "customer.subscription.created", "customer.subscription.updated", "customer.subscription.deleted", "invoice.paid", "invoice.payment_failed",
        "charge.refunded", "refund.updated", "charge.dispute.created", "charge.dispute.funds_withdrawn", "charge.dispute.funds_reinstated", "charge.dispute.closed",
    ];

    public BillingProvider Provider => BillingProvider.Stripe;
    public BillingEnvironment Environment => environment;
    public IReadOnlySet<string> Handled => Kinds;

    public VerifiedBillingEvent? Verify(ReadOnlyMemory<byte> body, string? signature, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(signature) || string.IsNullOrWhiteSpace(webhookSecret)) return null;
        try
        {
            EventUtility.ValidateSignature(new UTF8Encoding(false, true).GetString(body.Span), signature, webhookSecret, ToleranceSeconds, now.ToUnixTimeSeconds());
            using var json = JsonDocument.Parse(body); var root = json.RootElement;
            return new(root.GetProperty("livemode").GetBoolean() ? BillingEnvironment.Live : BillingEnvironment.Test, root.GetProperty("id").GetString() ?? "", root.GetProperty("type").GetString() ?? "",
                root.GetProperty("data").GetProperty("object").GetProperty("id").GetString() ?? "", DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("created").GetInt64()));
        }
        // Whatever is wrong with it, it isn't an event we can trust or read.
        catch (Exception error) when (error is StripeException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException) { return null; }
    }
}
