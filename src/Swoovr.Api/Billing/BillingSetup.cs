using Stripe;
using Swoovr.Domain;
using Swoovr.Infrastructure.Billing;

namespace Swoovr.Api.Billing;

/// <summary>D570 (issue 792; B127): connects the payment provider, only while <c>Billing:Enabled</c> is on. Of the hosted apps only UAT may switch it on (D577, HostingPolicy).</summary>
public static class BillingSetup
{
    private const string HttpName = "swoovr-stripe";

    public static bool Enabled(IConfiguration configuration) => configuration.GetValue("Billing:Enabled", false);

    /// <param name="worker">True only in the serving host with a database, so a command never runs jobs.</param>
    public static IServiceCollection AddSwoovrBilling(this IServiceCollection services, IConfiguration configuration, bool worker = false)
    {
        if (!Enabled(configuration)) return services;
        if (configuration["Billing:Provider"] is { Length: > 0 } provider && provider != "stripe") throw new InvalidOperationException("Billing:Provider must be stripe.");
        var settings = StripeSettings.Read(configuration["Billing:Stripe:SecretKey"], configuration["Billing:Stripe:PublishableKey"], configuration["Billing:Stripe:WebhookSecret"]);
        services.AddSingleton(settings);
        services.AddHttpClient(HttpName, http => http.Timeout = TimeSpan.FromSeconds(20));
        services.AddSingleton<IStripeClient>(p => settings.Client(p.GetRequiredService<IHttpClientFactory>().CreateClient(HttpName)));
        services.AddSingleton<StripeCatalogue>();
        services.AddSingleton<IBillingProvider>(p => new StripeBillingProvider(p.GetRequiredService<IStripeClient>(), settings.Environment));
        services.AddSingleton<IBillingCheckout, StripeCheckout>();
        // A wrong address stops the host now, not a member's checkout later.
        BillingMemberEndpoints.ReturnTo(configuration);
        services.AddScoped<BillingOperations>();
        services.AddScoped<BillingSync>();
        services.AddScoped<IBillingJobHandler, SettleOperationHandler>();
        services.AddScoped<IBillingJobHandler, BillingEventHandler>();
        services.AddScoped<IBillingJobHandler, SyncSubscriptionHandler>();
        services.AddScoped<BillingJobRunner>();
        if (settings.WebhookSecret is { } secret)
        {
            services.AddSingleton<IBillingEventVerifier>(new StripeEventVerifier(secret, settings.Environment));
            services.AddScoped<BillingInbox>();
        }
        if (worker && configuration.GetValue("Billing:Worker", true)) services.AddHostedService<BillingWorker>();
        return services;
    }
}
