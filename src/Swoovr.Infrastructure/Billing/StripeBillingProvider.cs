using System.Net;
using Stripe;
using Swoovr.Domain;

namespace Swoovr.Infrastructure.Billing;

/// <summary>
/// D570 (issue 792; B091, B094, B095): Stripe behind the provider contract. Every change carries the operation's key, both as
/// Stripe's idempotency key and as metadata on what it makes, so an unclear result can be looked up. Stripe receives the
/// account's id and nothing else about the member.
/// </summary>
public sealed class StripeBillingProvider(IStripeClient client, BillingEnvironment environment) : IBillingProvider
{
    public const string AccountMetadata = "swoovr_account", OperationMetadata = "swoovr_operation";

    public BillingProvider Provider => BillingProvider.Stripe;
    public BillingEnvironment Environment => environment;
    public BillingCapabilities Capabilities => BillingCapabilities.Customers | BillingCapabilities.Renewal | BillingCapabilities.EndNow | BillingCapabilities.Refunds | BillingCapabilities.PartialRefunds;

    public async Task<string> ExecuteAsync(BillingCommand command, string key, CancellationToken cancellationToken)
    {
        var once = new RequestOptions { IdempotencyKey = key };
        try
        {
            return command switch
            {
                CreateCustomer c => (await new CustomerService(client).CreateAsync(new CustomerCreateOptions
                    { Metadata = new() { [AccountMetadata] = c.AccountId.ToString(), [OperationMetadata] = key } }, once, cancellationToken)).Id,
                SetRenewal r => (await new SubscriptionService(client).UpdateAsync(r.SubscriptionId, new SubscriptionUpdateOptions { CancelAtPeriodEnd = !r.Renews }, once, cancellationToken)).Id,
                EndSubscription e => (await new SubscriptionService(client).CancelAsync(e.SubscriptionId, new SubscriptionCancelOptions { InvoiceNow = false, Prorate = false }, once, cancellationToken)).Id,
                RefundPayment p => (await new RefundService(client).CreateAsync(new RefundCreateOptions
                    { PaymentIntent = p.PaymentReference, Amount = p.AmountMinor, Metadata = new() { [OperationMetadata] = key } }, once, cancellationToken)).Id,
                _ => throw new NotSupportedException("Not a Stripe command."),
            };
        }
        catch (StripeException error) when (Refused(error)) { throw new BillingRefusedException(Code(error)); }
    }

    /// <summary>
    /// Asked about an earlier command. Stripe repeats the stored answer to a key for at least 24 hours, and its search is up to
    /// date long before that, so "not found" may safely be sent again with the same key.
    /// </summary>
    public async Task<ProviderFinding> FindAsync(BillingCommand command, string key, CancellationToken cancellationToken)
    {
        switch (command)
        {
            case CreateCustomer:
                var customers = await new CustomerService(client).SearchAsync(new CustomerSearchOptions { Query = $"metadata['{OperationMetadata}']:'{key}'", Limit = 1 }, cancellationToken: cancellationToken);
                return Found(customers.Data.FirstOrDefault()?.Id);
            case SetRenewal renewal:
                var current = await ReadAsync(renewal.SubscriptionId, cancellationToken);
                return Found(current is { Status: not SubscriptionStatuses.Canceled } && current.CancelAtPeriodEnd == !renewal.Renews ? current.Id : null);
            case EndSubscription end:
                var ended = await ReadAsync(end.SubscriptionId, cancellationToken);
                return Found(ended?.Status == SubscriptionStatuses.Canceled ? ended.Id : null);
            case RefundPayment refund:
                await foreach (var made in new RefundService(client).ListAutoPagingAsync(new RefundListOptions { PaymentIntent = refund.PaymentReference, Limit = 100 }, cancellationToken: cancellationToken))
                    if (made.Metadata.GetValueOrDefault(OperationMetadata) == key) return Found(made.Id);
                return Found(null);
            default:
                return new(ProviderAnswer.Unknown);
        }
    }

    public async Task<ProviderSubscription?> SubscriptionAsync(string id, CancellationToken cancellationToken)
    {
        if (await ReadAsync(id, cancellationToken) is not { } s) return null;
        // The period's end is paid for only while Stripe calls the subscription active; when a renewal failed it isn't.
        var end = s.Status == SubscriptionStatuses.Active ? s.Items?.Data.Select(i => (DateTime?)i.CurrentPeriodEnd).Max() : null;
        return new(s.Id, s.CustomerId, s.Status, !s.CancelAtPeriodEnd && s.CancelAt is null && s.Status != SubscriptionStatuses.Canceled,
            end is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : null);
    }

    private async Task<Subscription?> ReadAsync(string id, CancellationToken cancellationToken)
    {
        try { return await new SubscriptionService(client).GetAsync(id, cancellationToken: cancellationToken); }
        catch (StripeException error) when (error.HttpStatusCode == HttpStatusCode.NotFound) { return null; }
    }

    private static ProviderFinding Found(string? reference) => reference is null ? new(ProviderAnswer.NeverHappened) : new(ProviderAnswer.Done, reference);

    /// <summary>
    /// Only these mean that nothing changed and that asking again would not help. A wrong key or permission (401, 403), a clash on
    /// the key (409, idempotency_error), a rate limit (429) and Stripe's own errors (5xx) may pass, so the operation stays open.
    /// </summary>
    private static bool Refused(StripeException error) =>
        error.HttpStatusCode is HttpStatusCode.BadRequest or HttpStatusCode.PaymentRequired or HttpStatusCode.NotFound && error.StripeError is { } detail && detail.Type != "idempotency_error";

    /// <summary>Stripe's short code, never its message: that can quote what was sent.</summary>
    private static string Code(StripeException error) => error.StripeError?.Code ?? error.StripeError?.Type ?? "refused";
}
