namespace Swoovr.Domain;

public enum CheckoutState { Open, Complete, Expired }
/// <summary>A started checkout. The secret lets this member's browser show its form; it is never stored or logged.</summary>
public sealed record StartedCheckout(string Id, string ClientSecret);
public sealed record CheckoutStatus(string CustomerId, CheckoutState State, string? SubscriptionId);

/// <summary>
/// D572 (issue 792; B048, B114): the provider's own payment form and billing page. Starting one charges nothing: only the member
/// can, in the provider's form. So nothing here is a stored operation; what was paid is always read back by the sync (D571).
/// </summary>
public interface IBillingCheckout
{
    Task<StartedCheckout> StartAsync(string customerId, PlanPrice plan, Uri returnTo, CancellationToken cancellationToken);
    /// <summary>Null when the provider doesn't know it.</summary>
    Task<CheckoutStatus?> ReadAsync(string checkoutId, CancellationToken cancellationToken);
    /// <summary>Closes the customer's open checkouts. False when one can't be closed because a payment in it is under way.</summary>
    Task<bool> CloseOpenAsync(string customerId, CancellationToken cancellationToken);
    /// <summary>The customer's subscriptions that haven't ended, by the provider's own list.</summary>
    Task<IReadOnlyList<string>> SubscriptionsAsync(string customerId, CancellationToken cancellationToken);
    /// <summary>A short-lived address where the customer manages cards and invoices, and can cancel.</summary>
    Task<Uri> ManageAsync(string customerId, Uri returnTo, CancellationToken cancellationToken);
}
