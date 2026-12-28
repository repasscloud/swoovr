using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Stripe;
using Swoovr.Api.Accounts;
using Swoovr.Api.Moderation;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Billing;
using Swoovr.Infrastructure.Persistence;
using Account = Swoovr.Domain.Account;
using PlanTier = Swoovr.Domain.PlanTier;

namespace Swoovr.Api.Billing;

/// <summary>
/// D572 (issue 792; B029, B040, B048, B049, B107, B114): a member buys a plan in Stripe's form and manages it on Stripe's page. The
/// server decides the plan, price, customer and return address; coming back from Stripe gives nothing by itself. Without billing
/// there are no such routes.
/// </summary>
public static class BillingMemberEndpoints
{
    public const string ReturnPath = "account/membership";

    public static void Map(WebApplication app)
    {
        if (!BillingSetup.Enabled(app.Configuration)) return;
        var billing = app.MapGroup("/api/me/billing").RequireAuthorization();
        billing.MapGet("", ViewAsync);
        billing.MapPost("/checkout", StartAsync);
        billing.MapPost("/checkout/{id}", CheckAsync);
        billing.MapPost("/portal", PortalAsync);
    }

    /// <summary>Where Stripe sends the member back to: from configuration only, never from the request.</summary>
    public static Uri? ReturnTo(IConfiguration configuration) => configuration["Billing:ReturnOrigin"] is not { Length: > 0 } value ? null
        : Uri.TryCreate(value, UriKind.Absolute, out var origin) && (origin.Scheme == "https" || origin.Scheme == "http" && origin.IsLoopback) && origin is { AbsolutePath: "/", Query: "", Fragment: "", UserInfo: "" }
            ? new Uri(origin, ReturnPath) : throw new InvalidOperationException("Billing:ReturnOrigin must be the web address without a path, HTTPS unless it is localhost.");

    // A suspended member can still see and cancel what they pay for.
    public static async Task<IResult> ViewAsync(ClaimsPrincipal user, AccountResolver accounts, StripeSettings settings, IConfiguration configuration, CancellationToken cancellationToken)
    {
        var (current, denied) = await AccountEndpoints.MemberAsync(user, accounts, cancellationToken, barredExempt: true);
        if (denied is not null) return denied;
        var (db, me) = (accounts.Db!, current!.Account!.Id);
        // Whoever takes the payment: a member who pays through a store can't buy the same thing again here.
        var own = await SubscriptionsAsync(db, me, settings.Environment, cancellationToken);
        var portal = await db.BillingCustomers.AsNoTracking().AnyAsync(c => c.AccountId == me && c.Provider == BillingProvider.Stripe && c.Environment == settings.Environment, cancellationToken);
        return Results.Ok(new MemberBillingView(own.Count == 0 && settings.PublishableKey is not null && ReturnTo(configuration) is not null,
            PlanPrices.All.Select(p => new PlanOffer(AccountEndpoints.Wire(p.Tier), AccountEndpoints.Wire(p.Interval), p.Price.Currency, p.Price.Minor)).ToList(),
            own, portal));
    }

    public static async Task<IResult> StartAsync(CheckoutRequest request, ClaimsPrincipal user, AccountResolver accounts, BillingOperations operations, IBillingCheckout checkout, BillingSync sync, StripeSettings settings,
        IConfiguration configuration, TimeProvider clock, ILoggerFactory logs, CancellationToken cancellationToken)
    {
        var (current, denied) = await AccountEndpoints.MemberAsync(user, accounts, cancellationToken);
        if (denied is not null) return denied;
        if (PlanPrices.All.SingleOrDefault(p => AccountEndpoints.Wire(p.Tier) == request.Tier && AccountEndpoints.Wire(p.Interval) == request.Interval) is not { } plan)
            return AccountEndpoints.Problem(400, BillingProblems.InvalidPlan, "Choose a plan.");
        if (settings.PublishableKey is not { } key || ReturnTo(configuration) is not { } returnTo) return Unavailable();
        var (db, me) = (accounts.Db!, current!.Account!.Id);
        try
        {
            // Refused before anything is made at Stripe, so a member who can't buy never gets an empty billing page there; asked again below, under the lease.
            if (await RefusedAsync() is { } early) return early;
            if (await operations.EnsureCustomerAsync(me, cancellationToken) is not { } customer) return Unavailable();
            // One checkout at a time for a member, across tabs and API replicas.
            await using var lease = await AccountLifecycleLease.AcquireAsync(db, me, cancellationToken);
            if (!await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == me && a.Status == AccountStatus.Active, cancellationToken)) return Results.Forbid();
            if (await RefusedAsync() is { } refused) return refused;
            // Closing open forms first means a payment finished meanwhile is in the list that follows (B029).
            if (!await checkout.CloseOpenAsync(customer.ProviderCustomerId, cancellationToken)) return AccountEndpoints.Problem(409, BillingProblems.PaymentPending, "A payment is still being processed.");
            var there = await checkout.SubscriptionsAsync(customer.ProviderCustomerId, cancellationToken);
            if (there.Count > 0)
            {
                // Paid for, but its event hasn't come: record it now, so the member gets the plan instead of a second charge.
                try { foreach (var id in there) await sync.SubscriptionAsync(id, cancellationToken); } catch (BillingJobException) { }
                return Subscribed();
            }
            var started = await checkout.StartAsync(customer.ProviderCustomerId, plan, returnTo, cancellationToken);
            return Results.Ok(new CheckoutStarted(started.ClientSecret, key));
        }
        catch (Exception error) when (Outage(error, cancellationToken)) { return Failed(logs, "start", error); }

        async Task<IResult?> RefusedAsync()
        {
            if (await Current(db, me, settings.Environment).AnyAsync(cancellationToken)) return Subscribed();
            // B107: no charge for what the member already has for free, and none beside it without their clear agreement.
            var have = await Entitlements.PlanAsync(db, current.Profile!, clock.GetUtcNow(), cancellationToken);
            if (!have.Complimentary) return null;
            if (Enum.Parse<PlanTier>(have.Tier, true) >= plan.Tier) return AccountEndpoints.Problem(409, BillingProblems.Complimentary, "You already have this plan for free.");
            return request.BesideComplimentary ? null : AccountEndpoints.Problem(409, BillingProblems.ComplimentaryLower, "Confirm that you want to pay now while your complimentary plan is running.");
        }
    }

    /// <summary>
    /// Asked when the member comes back. Stripe is read again here, so the plan is there at once even if the event is late; the
    /// address the browser came with proves nothing.
    /// </summary>
    public static async Task<IResult> CheckAsync(string id, ClaimsPrincipal user, AccountResolver accounts, IBillingCheckout checkout, IBillingProvider provider, BillingSync sync, TimeProvider clock, ILoggerFactory logs, CancellationToken cancellationToken)
    {
        var (current, denied) = await AccountEndpoints.MemberAsync(user, accounts, cancellationToken);
        if (denied is not null) return denied;
        var (db, me) = (accounts.Db!, current!.Account!.Id);
        if (!id.StartsWith("cs_", StringComparison.Ordinal) || id.Length > 200) return NotFound();
        try
        {
            var customer = await db.BillingCustomers.AsNoTracking().SingleOrDefaultAsync(c => c.AccountId == me && c.Provider == provider.Provider && c.Environment == provider.Environment, cancellationToken);
            // Someone else's checkout looks the same as none.
            if (customer is null || await checkout.ReadAsync(id, cancellationToken) is not { } status || status.CustomerId != customer.ProviderCustomerId) return NotFound();
            if (status.State != CheckoutState.Complete) return Results.Ok(new CheckoutResult(AccountEndpoints.Wire(status.State)));
            if (status.SubscriptionId is not { } subscription) return Results.Ok(new CheckoutResult("pending"));
            await sync.SubscriptionAsync(subscription, cancellationToken);
            var now = clock.GetUtcNow();
            var given = await db.Entitlements.AsNoTracking().AnyAsync(e => e.AccountId == me && e.RevokedAt == null && e.EndsAt > now
                && db.BillingSubscriptions.Any(s => s.Id == e.BillingSubscriptionId && s.ProviderSubscriptionId == subscription), cancellationToken);
            return Results.Ok(new CheckoutResult(given ? "paid" : "pending"));
        }
        // The event, and its job on the failed list, still stand.
        catch (BillingJobException) { return Results.Ok(new CheckoutResult("pending")); }
        catch (Exception error) when (Outage(error, cancellationToken)) { return Failed(logs, "check", error); }
    }

    public static async Task<IResult> PortalAsync(ClaimsPrincipal user, AccountResolver accounts, IBillingCheckout checkout, IBillingProvider provider, IConfiguration configuration, ILoggerFactory logs, CancellationToken cancellationToken)
    {
        var (current, denied) = await AccountEndpoints.MemberAsync(user, accounts, cancellationToken, barredExempt: true);
        if (denied is not null) return denied;
        if (ReturnTo(configuration) is not { } returnTo) return Unavailable();
        var customer = await accounts.Db!.BillingCustomers.AsNoTracking().SingleOrDefaultAsync(c => c.AccountId == current!.Account!.Id && c.Provider == provider.Provider && c.Environment == provider.Environment, cancellationToken);
        if (customer is null) return AccountEndpoints.Problem(404, BillingProblems.NothingToManage, "There is nothing to manage yet.");
        try { return Results.Ok(new BillingPortalLink((await checkout.ManageAsync(customer.ProviderCustomerId, returnTo, cancellationToken)).AbsoluteUri)); }
        catch (Exception error) when (Outage(error, cancellationToken)) { return Failed(logs, "portal", error); }
    }

    /// <summary>What the member pays for now, from any provider, the higher plan first.</summary>
    public static async Task<IReadOnlyList<MemberSubscriptionView>> SubscriptionsAsync(SwoovrDbContext db, Guid account, BillingEnvironment environment, CancellationToken cancellationToken) =>
        (await Current(db, account, environment).ToListAsync(cancellationToken)).OrderByDescending(s => s.Tier).ThenByDescending(s => s.PaidThrough)
            .Select(s => new MemberSubscriptionView(AccountEndpoints.Wire(s.Tier), AccountEndpoints.Wire(s.Interval), s.Currency, s.PriceMinor, AccountEndpoints.Wire(s.State), s.Renews, s.PaidThrough,
                AccountEndpoints.Wire(s.Provider), BillingStores.ManageUrl(s.Provider))).ToList();

    private static IQueryable<BillingSubscription> Current(SwoovrDbContext db, Guid account, BillingEnvironment environment) => db.BillingSubscriptions.AsNoTracking()
        .Where(s => s.AccountId == account && s.Environment == environment && (s.State == BillingState.Active || s.State == BillingState.PastDue));

    private static bool Outage(Exception error, CancellationToken cancellationToken) => error is StripeException or HttpRequestException or BillingRefusedException or BillingBusyException || error is TaskCanceledException && !cancellationToken.IsCancellationRequested;
    private static IResult Failed(ILoggerFactory logs, string step, Exception error)
    {
        // Never Stripe's message: it can repeat what was sent.
        logs.CreateLogger("Swoovr.Api.Billing.Member").LogWarning("Billing {Step} failed: {Error} {Code}.", step, error.GetType().Name, (error as StripeException)?.StripeError?.Code ?? (error as BillingRefusedException)?.Code ?? "none");
        return Unavailable();
    }
    private static IResult Subscribed() => AccountEndpoints.Problem(409, BillingProblems.AlreadySubscribed, "You already have a paid plan.");
    private static IResult Unavailable() => AccountEndpoints.Problem(503, BillingProblems.Unavailable, "Payments aren't available right now.");
    private static IResult NotFound() => AccountEndpoints.Problem(404, ProblemCodes.NotAvailable, "That checkout isn't available.");
}
