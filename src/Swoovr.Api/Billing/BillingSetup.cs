using Stripe;
using Swoovr.Domain;
using Swoovr.Infrastructure.Billing;

namespace Swoovr.Api.Billing;

/// <summary>D570 (issue 792; B127): connects the payment provider, only while <c>Billing:Enabled</c> is on. No hosted app may switch it on (HostingPolicy).</summary>
public static class BillingSetup
{
    private const string HttpName = "swoovr-stripe";

    public static bool Enabled(IConfiguration configuration) => configuration.GetValue("Billing:Enabled", false);

    public static IServiceCollection AddSwoovrBilling(this IServiceCollection services, IConfiguration configuration)
    {
        if (!Enabled(configuration)) return services;
        if (configuration["Billing:Provider"] is { Length: > 0 } provider && provider != "stripe") throw new InvalidOperationException("Billing:Provider must be stripe.");
        var settings = StripeSettings.Read(configuration["Billing:Stripe:SecretKey"], configuration["Billing:Stripe:PublishableKey"], configuration["Billing:Stripe:WebhookSecret"]);
        services.AddSingleton(settings);
        services.AddHttpClient(HttpName, http => http.Timeout = TimeSpan.FromSeconds(20));
        services.AddSingleton<IStripeClient>(p => settings.Client(p.GetRequiredService<IHttpClientFactory>().CreateClient(HttpName)));
        services.AddSingleton<StripeCatalogue>();
        services.AddSingleton<IBillingProvider>(p => new StripeBillingProvider(p.GetRequiredService<IStripeClient>(), settings.Environment));
        services.AddScoped<BillingOperations>();
        return services;
    }
}
