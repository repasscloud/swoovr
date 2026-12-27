using Stripe;
using Swoovr.Domain;

namespace Swoovr.Infrastructure.Billing;

/// <summary>
/// D570 (issue 792; B112, B113, B127): Stripe settings, from configuration only. The key itself says which side it belongs to.
/// Only a test key is accepted: live payments wait for Stripe's approval (Q239) and the owner's, so a live key stops the host.
/// </summary>
public sealed record StripeSettings(string SecretKey, string? PublishableKey, string? WebhookSecret)
{
    public BillingEnvironment Environment => BillingEnvironment.Test;

    /// <summary>Checks the settings. Errors name the setting, never its value.</summary>
    public static StripeSettings Read(string? secretKey, string? publishableKey, string? webhookSecret)
    {
        if (string.IsNullOrWhiteSpace(secretKey)) throw new InvalidOperationException("Billing:Stripe:SecretKey is required while billing is enabled.");
        if (!Starts(secretKey, "rk_test_", "sk_test_")) throw new InvalidOperationException("Billing:Stripe:SecretKey must be a Stripe test key. Live payments are not approved.");
        if (!string.IsNullOrWhiteSpace(publishableKey) && !Starts(publishableKey, "pk_test_")) throw new InvalidOperationException("Billing:Stripe:PublishableKey must be a Stripe test key. Live payments are not approved.");
        if (!string.IsNullOrWhiteSpace(webhookSecret) && !Starts(webhookSecret, "whsec_")) throw new InvalidOperationException("Billing:Stripe:WebhookSecret isn't a webhook signing secret.");
        return new(secretKey, Blank(publishableKey), Blank(webhookSecret));
    }

    /// <summary>
    /// A client of its own, never the library's shared key. One quick retry: Stripe gets the same idempotency key, and a change
    /// that stays unclear is settled later by its operation (D565).
    /// </summary>
    public StripeClient Client(HttpClient http) => new(new StripeClientOptions { ApiKey = SecretKey, HttpClient = new SystemNetHttpClient(http, maxNetworkRetries: 1, enableTelemetry: false) });

    // A record prints its values; a key must never reach a log.
    public override string ToString() => nameof(StripeSettings);

    private static bool Starts(string value, params string[] prefixes) => prefixes.Any(p => value.StartsWith(p, StringComparison.Ordinal) && value.Length > p.Length);
    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
