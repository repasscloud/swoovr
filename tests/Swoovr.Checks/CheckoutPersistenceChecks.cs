using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Swoovr.Api.Accounts;
using Swoovr.Api.Auth;
using Swoovr.Api.Billing;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Billing;
using Swoovr.Infrastructure.Persistence;

/// <summary>D572 (#792; B004, B029, B040, B107, B116) on real PostgreSQL through the member routes, with a stand-in for Stripe.</summary>
static class CheckoutPersistenceChecks
{
    /// <summary>What Stripe's checkout would do. Paying is the check's own act, as it is the member's.</summary>
    private sealed class FakeCheckout(FakeBillingProvider provider) : IBillingCheckout
    {
        public sealed class Session { public required string Id, Customer; public required PlanPrice Plan; public required Uri Return; public CheckoutState State; public string? Subscription; public bool Processing; }
        public ConcurrentDictionary<string, Session> Sessions { get; } = new();
        public Exception? Failure;
        private void Try() { if (Failure is not null) throw Failure; }
        public async Task<StartedCheckout> StartAsync(string customerId, PlanPrice plan, Uri returnTo, CancellationToken cancellationToken)
        {
            Try(); await Task.Delay(20, cancellationToken); var id = "cs_test_" + Guid.NewGuid().ToString("N");
            Sessions[id] = new() { Id = id, Customer = customerId, Plan = plan, Return = returnTo }; return new(id, id + "_secret");
        }
        public Task<CheckoutStatus?> ReadAsync(string id, CancellationToken cancellationToken) { Try(); return Task.FromResult(Sessions.TryGetValue(id, out var s) ? new CheckoutStatus(s.Customer, s.State, s.Subscription) : null); }
        public Task<bool> CloseOpenAsync(string customerId, CancellationToken cancellationToken)
        {
            Try(); var open = Sessions.Values.Where(s => s.Customer == customerId && s.State == CheckoutState.Open).ToList();
            foreach (var s in open.Where(s => !s.Processing)) s.State = CheckoutState.Expired;
            return Task.FromResult(open.All(s => !s.Processing));
        }
        public Task<IReadOnlyList<string>> SubscriptionsAsync(string customerId, CancellationToken cancellationToken) { Try(); return Task.FromResult<IReadOnlyList<string>>(provider.Subscriptions.Values.Where(s => s.CustomerId == customerId && s.Billing != BillingState.Ended).Select(s => s.Id).ToList()); }
        public Task<Uri> ManageAsync(string customerId, Uri returnTo, CancellationToken cancellationToken) { Try(); return Task.FromResult(new Uri("https://billing.example.test/" + customerId)); }
        public string Pay(string id, DateTimeOffset now, bool confirmed = true)
        {
            var s = Sessions[id]; var sub = "sub_" + Guid.NewGuid().ToString("N"); var pi = "pi_" + sub;
            provider.Payments[pi] = new(pi, s.Customer, null, [], []);
            provider.Subscriptions[sub] = new(sub, s.Customer, "active", BillingState.Active, true, now, null, "price", s.Plan, confirmed ? [new(pi, s.Plan.Price, new(0, "AUD"), new(0, "AUD"), now)] : [])
                { PaidThrough = confirmed ? s.Plan.Interval == BillingInterval.Year ? now.AddYears(1) : now.AddMonths(1) : null };
            (s.State, s.Subscription) = (CheckoutState.Complete, sub); return sub;
        }
    }

    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        void Check(string what, bool ok) => check("D572 " + what, ok);
        var now = PgClock.UtcNow; var keycloak = new KeycloakOptions { BaseUrl = "https://auth.example.test" };
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Phone:Required"] = "false", ["Billing:ReturnOrigin"] = "http://localhost:5081/" }).Build();
        var settings = StripeSettings.Read("rk_test_fictional", "pk_test_fictional", null);
        var provider = new FakeBillingProvider(); var checkout = new FakeCheckout(provider); var accountsMade = new List<Guid>();
        async Task Db(Func<SwoovrDbContext, Task> act) { await using var db = new SwoovrDbContext(options); await act(db); }
        await Db(db => db.Database.MigrateAsync());

        async Task<(Account Account, ClaimsPrincipal User)> Member()
        {
            var a = new Account { Id = Guid.NewGuid(), Realm = AccountRealm.Members, Issuer = keycloak.Issuer(keycloak.MembersRealm), Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now,
                Email = "fictional.buyer." + Guid.NewGuid().ToString("N")[..8] + "@example.test", EmailAcceptedAt = now, RegisteredFirstName = "Fictional", RegisteredLastName = "Buyer", RegisteredNamesConfirmedAt = now };
            await Db(async db =>
            {
                db.Accounts.Add(a); db.MemberProfiles.Add(new MemberProfile { AccountId = a.Id, PublicId = Guid.NewGuid(), DisplayName = "Fictional buyer", AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1) });
                db.BetaEnrolments.Add(new BetaEnrolment { Id = Guid.NewGuid(), Email = a.Email!, AccountId = a.Id, CreatedAt = now, ActivatedAt = now }); await db.SaveChangesAsync();
            });
            accountsMade.Add(a.Id); var at = now.ToUnixTimeSeconds().ToString();
            return (a, new(new ClaimsIdentity([new("iss", a.Issuer), new("sub", a.Subject), new("email", a.Email!), new("email_verified", "true"), new("auth_time", at), new("iat", at), new("amr", "pwd"), new("azp", "swoovr-web"), new("sid", "buyer")], "checks")));
        }
        async Task<IResult> Call(Func<AccountResolver, IServiceProvider, Task<IResult>> run, IConfiguration? other = null)
        {
            await using var db = new SwoovrDbContext(options); var c = other ?? config;
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton(c).AddSingleton(TimeProvider.System).AddSingleton<IBillingProvider>(provider).AddSingleton(settings).AddSingleton<BillingOperations>().AddSingleton<BillingSync>().BuildServiceProvider();
            return await run(new AccountResolver(services, keycloak, new SessionEvidencePolicy(new()), TimeProvider.System, c, new DevEnvironment(), NullLogger<AccountResolver>.Instance), services);
        }
        var logs = NullLoggerFactory.Instance;
        Task<IResult> Buy(ClaimsPrincipal user, string tier, string interval = "month", bool beside = false) => Call((a, s) => BillingMemberEndpoints.StartAsync(new(tier, interval, beside), user, a, s.GetRequiredService<BillingOperations>(), checkout, s.GetRequiredService<BillingSync>(), settings, config, TimeProvider.System, logs, default));
        async Task<string?> Back(ClaimsPrincipal user, string id) => Value<CheckoutResult>(await Call((a, s) => BillingMemberEndpoints.CheckAsync(id, user, a, checkout, provider, s.GetRequiredService<BillingSync>(), TimeProvider.System, logs, default)))?.State;
        Task<IResult> Manage(ClaimsPrincipal user) => Call((a, _) => BillingMemberEndpoints.PortalAsync(user, a, checkout, provider, config, logs, default));
        async Task<MemberBillingView> View(ClaimsPrincipal user) => Value<MemberBillingView>(await Call((a, _) => BillingMemberEndpoints.ViewAsync(user, a, settings, config, default)))!;
        async Task<PlanTier> Tier(Guid account) { var tier = PlanTier.Free; await Db(async db => tier = EntitlementPolicy.Effective(await db.Entitlements.Where(e => e.AccountId == account).ToListAsync(), false, PgClock.UtcNow)); return tier; }
        FakeCheckout.Session Open(string customer) => checkout.Sessions.Values.Single(s => s.Customer == customer && s.State == CheckoutState.Open);
        async Task<string> Customer(Guid account) { var id = ""; await Db(async db => id = await db.BillingCustomers.Where(c => c.AccountId == account).Select(c => c.ProviderCustomerId).SingleAsync()); return id; }
        try
        {
            var (ann, annUser) = await Member(); var before = await View(annUser);
            Check("a member sees the four approved prices", before is { CanBuy: true, Subscriptions: [], HasPortal: false } && before.Plans.Select(p => $"{p.Tier} {p.Interval} {p.Currency} {p.AmountMinor}").SequenceEqual(["plus month AUD 799", "plus year AUD 7999", "premium month AUD 1499", "premium year AUD 14999"]));
            Check("there is nothing to manage before buying", Code(await Manage(annUser)) == BillingProblems.NothingToManage);
            Check("only those plans exist", Code(await Buy(annUser, "free")) == BillingProblems.InvalidPlan && Code(await Buy(annUser, "plus", "week")) == BillingProblems.InvalidPlan && Code(await Buy(annUser, "Plus")) == BillingProblems.InvalidPlan);
            var started = await Buy(annUser, "plus"); var annCustomer = await Customer(ann.Id); var first = Open(annCustomer);
            Check("checkout starts for the chosen plan, with the browser's key only", Value<CheckoutStarted>(started) is { PublishableKey: "pk_test_fictional" } s1 && s1.ClientSecret == first.Id + "_secret" && first.Plan.Price == new Money(7_99, "AUD") && first.Return.AbsoluteUri == "http://localhost:5081/account/membership");
            Check("coming back without paying gives nothing", await Back(annUser, first.Id) == "open" && await Tier(ann.Id) == PlanTier.Free);
            await Buy(annUser, "premium", "year"); var second = Open(annCustomer);
            Check("a new checkout closes the one before it", first.State == CheckoutState.Expired && second.Plan.Price.Minor == 149_99 && await Back(annUser, first.Id) == "expired");
            var many = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Buy(annUser, "premium")));
            Check("five at once leave one open", many.All(r => Status(r) == 200) && checkout.Sessions.Values.Count(s => s.Customer == annCustomer && s.State == CheckoutState.Open) == 1);
            var last = Open(annCustomer); last.Processing = true;
            Check("while a payment is under way no other starts", Code(await Buy(annUser, "plus")) == BillingProblems.PaymentPending); last.Processing = false;

            var (bob, bobUser) = await Member();
            checkout.Pay(last.Id, now);
            Check("someone else's checkout is as good as none", await Back(bobUser, last.Id) is null && await Back(annUser, "cs_test_unknown") is null && await Back(annUser, "sub_1") is null && await Tier(bob.Id) == PlanTier.Free && await Tier(ann.Id) == PlanTier.Free);
            Check("a paid one gives the plan at once, without waiting for the event", await Back(annUser, last.Id) == "paid" && await Tier(ann.Id) == PlanTier.Premium && await Back(annUser, last.Id) == "paid");
            async Task<PlanView> Shown() { PlanView? plan = null; await Db(async db => plan = await Swoovr.Api.Moderation.Entitlements.PlanAsync(db, await db.MemberProfiles.SingleAsync(p => p.AccountId == ann.Id), PgClock.UtcNow, default)); return plan!; }
            var annSub = last.Subscription!; var through = provider.Subscriptions[annSub].PaidThrough;
            async Task Sync() => await Db(async db => await new BillingSync(db, provider, new BillingOperations(db, provider, TimeProvider.System), TimeProvider.System).SubscriptionAsync(annSub, default));
            Check("a plan that renews shows no end", await Shown() is { Tier: "premium", Source: "paid", EndsAt: null, Complimentary: false });
            provider.Subscriptions[annSub] = provider.Subscriptions[annSub] with { Renews = false }; await Sync();
            Check("a cancelled one shows the end of the paid time", (await Shown()).EndsAt == through);
            provider.Subscriptions[annSub] = provider.Subscriptions[annSub] with { Renews = true }; await Sync();
            Check("a second subscription is refused", Code(await Buy(annUser, "premium", "year")) == BillingProblems.AlreadySubscribed && Code(await Buy(annUser, "plus")) == BillingProblems.AlreadySubscribed);
            Check("the page shows what they have instead", await View(annUser) is { CanBuy: false, Subscriptions: [{ Tier: "premium", Interval: "month", AmountMinor: 14_99, State: "active", Renews: true, PaidThrough: not null, Provider: "stripe", ManageUrl: null }], HasPortal: true });
            Check("and opens Stripe's page for their own customer", Value<BillingPortalLink>(await Manage(annUser))?.Url == "https://billing.example.test/" + annCustomer);

            // The browser was closed after paying, and the event is late.
            await Buy(bobUser, "plus"); var bobOpen = Open(await Customer(bob.Id)); var bobSub = checkout.Pay(bobOpen.Id, now);
            Check("a paid plan we hadn't heard of is recorded, not sold again", Code(await Buy(bobUser, "plus")) == BillingProblems.AlreadySubscribed && await Tier(bob.Id) == PlanTier.Plus);

            var (cat, catUser) = await Member(); await Buy(catUser, "plus"); var catOpen = Open(await Customer(cat.Id)); checkout.Pay(catOpen.Id, now, confirmed: false);
            Check("a finished checkout whose payment isn't confirmed only waits", await Back(catUser, catOpen.Id) == "pending" && await Tier(cat.Id) == PlanTier.Free);

            // Beside a complimentary plan.
            var (dee, deeUser) = await Member();
            await Db(async db => { db.Entitlements.Add(new Entitlement { Id = Guid.NewGuid(), AccountId = dee.Id, Tier = PlanTier.Plus, Source = EntitlementSource.AdminGrant, StartsAt = now.AddDays(-1), EndsAt = now.AddDays(30), Reason = "Fictional grant", CreatedAt = now }); await db.SaveChangesAsync(); });
            Check("nobody pays for the plan they have for free, even when they agree", Code(await Buy(deeUser, "plus")) == BillingProblems.Complimentary && Code(await Buy(deeUser, "plus", beside: true)) == BillingProblems.Complimentary);
            Check("a higher one needs a clear yes", Code(await Buy(deeUser, "premium")) == BillingProblems.ComplimentaryLower && Status(await Buy(deeUser, "premium", beside: true)) == 200);

            // Paid through a phone's store (D574). Nothing writes such records yet, so these are made here.
            async Task Store(Guid account, BillingProvider store, PlanTier tier, bool renews = true)
            {
                var plan = PlanPrices.Find(tier, BillingInterval.Month)!; var id = store + "-" + Guid.NewGuid().ToString("N");
                await Db(async db =>
                {
                    var customer = new BillingCustomer { Id = Guid.NewGuid(), AccountId = account, Provider = store, Environment = BillingEnvironment.Test, ProviderCustomerId = "buyer-" + id, CreatedAt = now }; db.Add(customer); await db.SaveChangesAsync();
                    var row = new BillingSubscription { Id = Guid.NewGuid(), CustomerId = customer.Id, AccountId = account, Provider = store, Environment = BillingEnvironment.Test, ProviderSubscriptionId = id, ProviderPriceId = plan.Key, Tier = tier,
                        Interval = BillingInterval.Month, Currency = "AUD", PriceMinor = plan.Price.Minor, ProviderState = "active", State = BillingState.Active, Renews = renews, PaidThrough = now.AddDays(20), CreatedAt = now.AddDays(-10), UpdatedAt = now.AddDays(-10) }; db.Add(row); await db.SaveChangesAsync();
                    db.Add(new Entitlement { Id = Guid.NewGuid(), AccountId = account, Tier = tier, Source = EntitlementSource.Paid, BillingSubscriptionId = row.Id, StartsAt = now.AddDays(-10), EndsAt = now.AddDays(27), Reason = "subscription", CreatedAt = now }); await db.SaveChangesAsync();
                });
            }
            var (eve, eveUser) = await Member(); await Store(eve.Id, BillingProvider.Apple, PlanTier.Plus); var (fin, finUser) = await Member(); await Store(fin.Id, BillingProvider.Google, PlanTier.Premium);
            Check("a member billed by Apple is told so, with Apple's page", await View(eveUser) is { CanBuy: false, HasPortal: false, Subscriptions: [{ Provider: "apple", ManageUrl: "https://apps.apple.com/account/subscriptions", Tier: "plus", Renews: true }] } && await Tier(eve.Id) == PlanTier.Plus);
            Check("and one billed by Google, with Google's", await View(finUser) is { CanBuy: false, HasPortal: false, Subscriptions: [{ Provider: "google", ManageUrl: "https://play.google.com/store/account/subscriptions", Tier: "premium" }] });
            var customers = 0; await Db(async db => customers = await db.BillingCustomers.CountAsync(c => (c.AccountId == eve.Id || c.AccountId == fin.Id) && c.Provider == BillingProvider.Stripe));
            Check("a member who pays through a store can't also buy here, nor open Stripe's page", customers == 0 && Code(await Buy(eveUser, "premium")) == BillingProblems.AlreadySubscribed && Code(await Buy(finUser, "plus")) == BillingProblems.AlreadySubscribed);
            await Store(eve.Id, BillingProvider.Google, PlanTier.Premium);
            Check("being refused leaves nothing at Stripe, so no empty billing page is offered", (await View(finUser)).HasPortal == false);
            Check("two stores at once are both shown, the higher plan first", (await View(eveUser)).Subscriptions.Select(s => s.Provider).SequenceEqual(["google", "apple"]));
            await Db(db => db.Accounts.Where(a => a.Id == fin.Id).ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, AccountStatus.PendingDeletion)));
            await Db(async db => { await SyncSubscriptionHandler.AddDueAsync(db, provider, PgClock.UtcNow, default); Check("Stripe is never asked about a store's subscription", !await db.BillingJobs.AnyAsync(j => db.BillingSubscriptions.Any(s => s.Id == j.SubjectId && s.Provider != BillingProvider.Stripe))); });

            // Stripe is down, or not fully set up.
            checkout.Failure = new HttpRequestException("fictional outage");
            Check("an outage says so and changes nothing", Code(await Buy(deeUser, "premium", beside: true)) == BillingProblems.Unavailable && Code(await Manage(annUser)) == BillingProblems.Unavailable && await Tier(ann.Id) == PlanTier.Premium); checkout.Failure = null;
            Check("without the browser's key nothing is offered", Value<MemberBillingView>(await Call((a, _) => BillingMemberEndpoints.ViewAsync(deeUser, a, StripeSettings.Read("rk_test_fictional", null, null), config, default))) is { CanBuy: false });

            // A suspended member can still stop paying, but not start.
            await Db(async db => { db.Sanctions.Add(new Sanction { Id = Guid.NewGuid(), AccountId = ann.Id, Kind = SanctionKind.Suspension, StartsAt = now.AddDays(-1), CreatedByRole = AccountRole.Admin, Reason = "Fictional" }); await db.SaveChangesAsync(); });
            Check("a suspended member can manage but not buy", Status(await Manage(annUser)) == 200 && (await View(annUser)).Subscriptions.Count == 1 && Status(await Buy(annUser, "plus")) == 403);

            // Deleting the account.
            await Db(db => db.Accounts.Where(a => a.Id == bob.Id).ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, AccountStatus.PendingDeletion)));
            Check("while an account is being deleted nothing can be bought", Status(await Buy(bobUser, "plus")) == 403);
            async Task<DeletionView> Leaving(Guid id) { DeletionView? view = null; await Call(async (a, s) => { view = await DeletionEndpoints.ViewAsync(a, await a.Db!.Accounts.SingleAsync(x => x.Id == id), null, default); return Results.Ok(); }); return view!; }
            Check("the deletion page is told what is still paid for, by whoever bills it, while deletion is pending too", (await Leaving(bob.Id)) is { State: "pending", Subscriptions: [{ Provider: "stripe", Tier: "plus", PaidThrough: not null }] } && (await Leaving(fin.Id)) is { State: "pending", Subscriptions: [{ Provider: "google", ManageUrl: not null }] });
            async Task<int> Asked(DateTimeOffset at) { await Db(async db => { await db.Accounts.Where(a => a.Id == bob.Id || a.Id == fin.Id).ExecuteUpdateAsync(u => u.SetProperty(a => a.DeletionRequestedAt, at)); foreach (var id in new[] { bob.Id, fin.Id }) await SyncSubscriptionHandler.AddForDeletionAsync(db, provider, await db.Accounts.SingleAsync(a => a.Id == id), at, default); }); var n = 0; await Db(async db => n = await db.BillingJobs.CountAsync(j => j.DedupeKey.StartsWith("deletion:"))); return n; }
            Check("asking to delete queues the end of renewal at once, for Stripe only, and again when asked again", await Asked(now) == 1 && await Asked(now.AddMinutes(5)) == 2);
            var due = 0; await Db(async db => due = await SyncSubscriptionHandler.AddDueAsync(db, provider, PgClock.UtcNow, default));
            await Db(async db => await new BillingSync(db, provider, new BillingOperations(db, provider, TimeProvider.System), TimeProvider.System).SubscriptionAsync(bobSub, default));
            await Db(async db => Check("and its renewal is turned off", due >= 1 && await db.BillingOperations.CountAsync(o => o.AccountId == bob.Id && o.Kind == SetRenewal.Name && o.State == BillingOperationState.Applied) == 1 && await db.BillingJobs.AnyAsync(j => j.Kind == SyncSubscriptionHandler.Name)));
            Check("the paid time itself isn't taken away", await Tier(bob.Id) == PlanTier.Plus);

            foreach (var bad in new[] { "http://swoovr.example.test/", "https://swoovr.example.test/path", "ftp://localhost/", "https://user@swoovr.example.test/", "nowhere" })
            {
                var refused = false; try { BillingMemberEndpoints.ReturnTo(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Billing:ReturnOrigin"] = bad }).Build()); } catch (InvalidOperationException) { refused = true; }
                Check($"'{bad}' isn't an address to return to", refused);
            }
        }
        finally { await Db(async db => { foreach (var id in accountsMade) { await db.Sanctions.Where(s => s.AccountId == id).ExecuteDeleteAsync(); } }); }
    }

    private static int? Status(IResult result) => (result as IStatusCodeHttpResult)?.StatusCode;
    private static T? Value<T>(IResult result) where T : class => (result as IValueHttpResult)?.Value as T;
    private static string? Code(IResult result) => (result as Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult)?.ProblemDetails.Extensions.TryGetValue("code", out var code) == true ? code as string : null;
    private sealed class DevEnvironment : IHostEnvironment { public string EnvironmentName { get; set; } = "Development"; public string ApplicationName { get; set; } = "Checks"; public string ContentRootPath { get; set; } = "/tmp"; public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider(); }
}
