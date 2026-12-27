using System.Collections.Concurrent;
using System.Net;
using Stripe;
using Swoovr.Domain;
using PlanTier = Swoovr.Domain.PlanTier;

namespace Swoovr.Infrastructure.Billing;

/// <summary>
/// D570 (issue 792): our plans in Stripe. Each plan is a product with a fixed id; each price is found by its own key and compared
/// with the approved amount every time it is first used, so a price edited in Stripe's dashboard is refused, not charged.
/// </summary>
public sealed class StripeCatalogue(IStripeClient client)
{
    private readonly ConcurrentDictionary<string, string> known = new();

    /// <summary>Stripe's price id for a plan, or null when it is missing or differs from the approved one.</summary>
    public async Task<string?> PriceAsync(PlanPrice plan, CancellationToken cancellationToken)
    {
        if (known.TryGetValue(plan.Key, out var id)) return id;
        var price = await FindAsync(plan, cancellationToken);
        return price is { Active: true } && Matches(price, plan) ? known.GetOrAdd(plan.Key, price.Id) : null;
    }

    /// <summary>The approved plan behind a Stripe price, or null for a price that isn't ours. One no longer sold still counts for its subscribers.</summary>
    public static PlanPrice? Plan(Price? price) => price?.LookupKey is { } key && PlanPrices.All.SingleOrDefault(p => p.Key == key) is { } plan && Matches(price, plan) ? plan : null;

    /// <summary>Makes what is missing and changes nothing that exists. Returns one line for each price; throws when one differs.</summary>
    public async Task<IReadOnlyList<string>> EnsureAsync(CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        foreach (var tier in PlanPrices.All.Select(p => p.Tier).Distinct())
        {
            var products = new ProductService(client);
            try { await products.GetAsync(Product(tier), cancellationToken: cancellationToken); }
            catch (StripeException error) when (error.HttpStatusCode == HttpStatusCode.NotFound)
            {
                await products.CreateAsync(new ProductCreateOptions { Id = Product(tier), Name = "Swoovr " + tier }, cancellationToken: cancellationToken);
            }
        }
        foreach (var plan in PlanPrices.All)
        {
            var price = await FindAsync(plan, cancellationToken);
            var made = price is null;
            price ??= await new PriceService(client).CreateAsync(new PriceCreateOptions
            {
                Product = Product(plan.Tier), Currency = plan.Price.Currency.ToLowerInvariant(), UnitAmount = plan.Price.Minor, LookupKey = plan.Key, Nickname = $"{plan.Tier} {plan.Interval.ToString().ToLowerInvariant()}ly",
                // Australian prices are shown and charged with any tax included.
                TaxBehavior = "inclusive", Recurring = new() { Interval = Every(plan.Interval) },
            }, new RequestOptions { IdempotencyKey = "swoovr-price-" + plan.Key }, cancellationToken);
            if (!price.Active || !Matches(price, plan)) throw new InvalidOperationException($"{plan.Key} exists in Stripe but differs from the approved price. Nothing was changed.");
            lines.Add($"{plan.Key}: {plan.Price.Currency} {plan.Price.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} ({(made ? "made" : "already there")})");
        }
        return lines;
    }

    private async Task<Price?> FindAsync(PlanPrice plan, CancellationToken cancellationToken) =>
        (await new PriceService(client).ListAsync(new PriceListOptions { LookupKeys = [plan.Key], Limit = 1 }, cancellationToken: cancellationToken)).Data.FirstOrDefault();

    private static bool Matches(Price price, PlanPrice plan) => price.ProductId == Product(plan.Tier) && price.UnitAmount == plan.Price.Minor
        && string.Equals(price.Currency, plan.Price.Currency, StringComparison.OrdinalIgnoreCase) && price.Recurring is { IntervalCount: 1, UsageType: "licensed" } recurring && recurring.Interval == Every(plan.Interval)
        // A fixed amount for each period: not by use, in tiers or in packages.
        && price.BillingScheme == "per_unit" && price.TransformQuantity is null;

    private static string Product(PlanTier tier) => "swoovr_" + tier.ToString().ToLowerInvariant();
    private static string Every(BillingInterval interval) => interval == BillingInterval.Year ? "year" : "month";
}
