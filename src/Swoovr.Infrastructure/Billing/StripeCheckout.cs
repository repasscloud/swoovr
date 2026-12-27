using System.Net;
using Stripe;
using Stripe.Checkout;
using Swoovr.Domain;
using Portal = Stripe.BillingPortal;

namespace Swoovr.Infrastructure.Billing;

/// <summary>D572 (issue 792): Stripe's embedded checkout form and its customer portal.</summary>
public sealed class StripeCheckout(IStripeClient client, StripeCatalogue catalogue) : IBillingCheckout
{
    private const string PortalMetadata = "swoovr_portal", PortalVersion = "v1";
    private string? portal;

    public async Task<StartedCheckout> StartAsync(string customerId, PlanPrice plan, Uri returnTo, CancellationToken cancellationToken)
    {
        var price = await catalogue.PriceAsync(plan, cancellationToken) ?? throw new BillingRefusedException("price-not-approved");
        var sessions = new SessionService(client);
        var session = await sessions.CreateAsync(new SessionCreateOptions
        {
            Mode = "subscription", UiMode = "embedded_page", Customer = customerId, LineItems = [new() { Price = price, Quantity = 1 }],
            // Stripe puts the id in here itself; it isn't a secret and proves nothing.
            ReturnUrl = returnTo.AbsoluteUri + "?checkout={CHECKOUT_SESSION_ID}",
            // The member pays the price we showed, in its currency.
            AdaptivePricing = new() { Enabled = false }, ExpiresAt = DateTime.UtcNow.AddHours(1), IntegrationIdentifier = "swoovr_checkout_kqzvbtnm",
        }, cancellationToken: cancellationToken);
        if (session.AmountTotal == plan.Price.Minor && string.Equals(session.Currency, plan.Price.Currency, StringComparison.OrdinalIgnoreCase)) return new(session.Id, session.ClientSecret);
        await sessions.ExpireAsync(session.Id, cancellationToken: cancellationToken);
        throw new BillingRefusedException("price-not-approved");
    }

    public async Task<CheckoutStatus?> ReadAsync(string checkoutId, CancellationToken cancellationToken)
    {
        try
        {
            var session = await new SessionService(client).GetAsync(checkoutId, cancellationToken: cancellationToken);
            return new(session.CustomerId ?? "", session.Status switch { "complete" => CheckoutState.Complete, "expired" => CheckoutState.Expired, _ => CheckoutState.Open }, session.SubscriptionId);
        }
        catch (StripeException error) when (error.HttpStatusCode == HttpStatusCode.NotFound) { return null; }
    }

    public async Task<bool> CloseOpenAsync(string customerId, CancellationToken cancellationToken)
    {
        var sessions = new SessionService(client);
        await foreach (var open in sessions.ListAutoPagingAsync(new SessionListOptions { Customer = customerId, Status = "open", Limit = 100 }, cancellationToken: cancellationToken))
        {
            try { await sessions.ExpireAsync(open.Id, cancellationToken: cancellationToken); }
            // Stripe refuses once it is paid or being paid. Paid ones show up as a subscription; the rest must be waited for.
            catch (StripeException error) when (error.HttpStatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
            {
                if (await ReadAsync(open.Id, cancellationToken) is { State: CheckoutState.Open }) return false;
            }
        }
        return true;
    }

    public async Task<IReadOnlyList<string>> SubscriptionsAsync(string customerId, CancellationToken cancellationToken)
    {
        var ids = new List<string>();
        // Without a status, Stripe lists every subscription that isn't canceled.
        await foreach (var one in new SubscriptionService(client).ListAutoPagingAsync(new SubscriptionListOptions { Customer = customerId, Limit = 100 }, cancellationToken: cancellationToken))
            if (one.Status is not (SubscriptionStatuses.Canceled or SubscriptionStatuses.IncompleteExpired)) ids.Add(one.Id);
        return ids;
    }

    public async Task<Uri> ManageAsync(string customerId, Uri returnTo, CancellationToken cancellationToken) =>
        new((await new Portal.SessionService(client).CreateAsync(new Portal.SessionCreateOptions { Customer = customerId, Configuration = portal ??= await PortalAsync(cancellationToken), ReturnUrl = returnTo.AbsoluteUri }, cancellationToken: cancellationToken)).Url);

    /// <summary>Our own portal settings, never the account's default: cards, invoices and cancelling at the end of the paid period. No plan changes (issue 794).</summary>
    private async Task<string> PortalAsync(CancellationToken cancellationToken)
    {
        var configurations = new Portal.ConfigurationService(client);
        await foreach (var existing in configurations.ListAutoPagingAsync(new Portal.ConfigurationListOptions { Active = true, Limit = 100 }, cancellationToken: cancellationToken))
            if (existing.Metadata?.GetValueOrDefault(PortalMetadata) == PortalVersion) return existing.Id;
        return (await configurations.CreateAsync(new Portal.ConfigurationCreateOptions
        {
            Metadata = new() { [PortalMetadata] = PortalVersion },
            Features = new()
            {
                InvoiceHistory = new() { Enabled = true }, PaymentMethodUpdate = new() { Enabled = true },
                SubscriptionCancel = new() { Enabled = true, Mode = "at_period_end" },
            },
        }, new RequestOptions { IdempotencyKey = "swoovr-portal-" + PortalVersion }, cancellationToken)).Id;
    }
}
