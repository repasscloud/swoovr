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
        var price = s.Items?.Data.Count == 1 ? s.Items.Data[0].Price : null;
        var payments = new List<ProviderInvoicePayment>(); DateTimeOffset? through = null;
        // Paid invoices are the only proof of payment; the subscription's own period moves on before a renewal is paid.
        await foreach (var invoice in new InvoiceService(client).ListAutoPagingAsync(new InvoiceListOptions { Subscription = id, Status = "paid", Limit = 100, Expand = ["data.payments"] }, cancellationToken: cancellationToken))
        {
            foreach (var line in invoice.Lines.Data.Where(l => l.Parent?.SubscriptionItemDetails is not null && l.Period is not null))
                if (through is null || Utc(line.Period.End) > through) through = Utc(line.Period.End);
            var paid = invoice.Payments?.Data.Where(p => p.Status == "paid" && p.Payment?.PaymentIntentId is not null && p.AmountPaid > 0).ToList() ?? [];
            foreach (var payment in paid)
            {
                var currency = invoice.Currency.ToUpperInvariant();
                // Tax and discount belong to the invoice; they are recorded with its first payment.
                var first = payment == paid[0];
                payments.Add(new(payment.Payment.PaymentIntentId, new(payment.AmountPaid ?? 0, currency), new(first ? Math.Min(invoice.TotalTaxes?.Sum(t => t.Amount) ?? 0, payment.AmountPaid ?? 0) : 0, currency),
                    new(first ? invoice.TotalDiscountAmounts?.Sum(d => d.Amount) ?? 0 : 0, currency), Utc(payment.StatusTransitions?.PaidAt ?? payment.Created)));
            }
        }
        return new(s.Id, s.CustomerId, s.Status, State(s.Status), !s.CancelAtPeriodEnd && s.CancelAt is null && s.Status != SubscriptionStatuses.Canceled,
            Utc(s.StartDate), s.EndedAt is { } ended ? Utc(ended) : null, price?.Id ?? "unknown", StripeCatalogue.Plan(price), payments) { PaidThrough = through };
    }

    public async Task<ProviderPayment?> PaymentAsync(string reference, CancellationToken cancellationToken)
    {
        PaymentIntent intent;
        try { intent = await new PaymentIntentService(client).GetAsync(reference, new PaymentIntentGetOptions { Expand = ["latest_charge.balance_transaction"] }, cancellationToken: cancellationToken); }
        catch (StripeException error) when (error.HttpStatusCode == HttpStatusCode.NotFound) { return null; }
        var refunds = new List<ProviderRefund>(); var disputes = new List<ProviderDispute>();
        if (intent.LatestCharge is { AmountRefunded: > 0 })
            await foreach (var refund in new RefundService(client).ListAutoPagingAsync(new RefundListOptions { PaymentIntent = reference, Limit = 100 }, cancellationToken: cancellationToken))
                if (refund.Status == "succeeded") refunds.Add(new(refund.Id, new(refund.Amount, refund.Currency.ToUpperInvariant()), Utc(refund.Created)));
        if (intent.LatestCharge is { Disputed: true })
            await foreach (var dispute in new DisputeService(client).ListAutoPagingAsync(new DisputeListOptions { PaymentIntent = reference, Limit = 100 }, cancellationToken: cancellationToken))
                // An inquiry ("warning_...") or one stopped before it began takes no money.
                if (!dispute.Status.StartsWith("warning_", StringComparison.Ordinal) && dispute.Status != "prevented")
                    disputes.Add(new(dispute.Id, new(dispute.Amount, dispute.Currency.ToUpperInvariant()), Utc(dispute.Created), dispute.Status == "won"));
        var settled = intent.LatestCharge?.BalanceTransaction; var into = settled?.Currency?.ToUpperInvariant();
        return new(intent.Id, intent.CustomerId, settled is not null && BillingCurrencies.Known(into) ? new(new(settled.Amount, into!), settled.ExchangeRate ?? 1m) : null, refunds, disputes);
    }

    public async Task<ProviderSubject> SubjectAsync(string eventType, string objectId, CancellationToken cancellationToken)
    {
        try
        {
            return eventType switch
            {
                _ when eventType.StartsWith("customer.subscription.", StringComparison.Ordinal) => new(SubscriptionId: objectId),
                _ when eventType.StartsWith("checkout.session.", StringComparison.Ordinal) => new((await new Stripe.Checkout.SessionService(client).GetAsync(objectId, cancellationToken: cancellationToken)).SubscriptionId),
                _ when eventType.StartsWith("invoice.", StringComparison.Ordinal) => new((await new InvoiceService(client).GetAsync(objectId, cancellationToken: cancellationToken)).Parent?.SubscriptionDetails?.SubscriptionId),
                _ when eventType.StartsWith("charge.dispute.", StringComparison.Ordinal) => new(PaymentReference: (await new DisputeService(client).GetAsync(objectId, cancellationToken: cancellationToken)).PaymentIntentId),
                _ when eventType.StartsWith("refund.", StringComparison.Ordinal) => new(PaymentReference: (await new RefundService(client).GetAsync(objectId, cancellationToken: cancellationToken)).PaymentIntentId),
                "charge.refunded" => new(PaymentReference: (await new ChargeService(client).GetAsync(objectId, cancellationToken: cancellationToken)).PaymentIntentId),
                _ => new(),
            };
        }
        catch (StripeException error) when (error.HttpStatusCode == HttpStatusCode.NotFound) { return new(); }
    }

    /// <summary>Stripe's words in ours. "Unpaid" and "paused" keep nothing beyond what was paid, like a failed renewal; an unknown word is treated the same.</summary>
    private static BillingState State(string status) => status switch
    {
        SubscriptionStatuses.Incomplete => BillingState.Incomplete,
        SubscriptionStatuses.Active or SubscriptionStatuses.Trialing => BillingState.Active,
        SubscriptionStatuses.Canceled or SubscriptionStatuses.IncompleteExpired => BillingState.Ended,
        _ => BillingState.PastDue,
    };

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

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
