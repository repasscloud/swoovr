using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Stripe;
using Swoovr.Api.Billing;
using Swoovr.Domain;
using Swoovr.Infrastructure.Billing;
using Swoovr.Infrastructure.Persistence;
using Account = Swoovr.Domain.Account;
using PlanTier = Swoovr.Domain.PlanTier;

/// <summary>
/// D571 (#793, #795; B001, B010, B093, B096–B098, B101–B105) on real PostgreSQL, in a database of its own: events signed the way
/// Stripe signs them go through the real address, inbox and worker; what the provider then says decides the plan.
/// </summary>
static class PaidAccessPersistenceChecks
{
    private const string Secret = "whsec_fictional";
    private sealed class Clock(DateTimeOffset now) : TimeProvider { public DateTimeOffset Now = now; public override DateTimeOffset GetUtcNow() => Now; }

    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_paid_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        try { await RunAsync(new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(new NpgsqlConnectionStringBuilder(original) { Database = name, Pooling = false }.ConnectionString).Options, check); }
        finally { await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync(); }
    }

    private static async Task RunAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        void Check(string what, bool ok) => check("D571 " + what, ok);
        var clock = new Clock(PgClock.UtcNow); var provider = new FakeBillingProvider();
        async Task Db(Func<SwoovrDbContext, Task> act) { await using var db = new SwoovrDbContext(options); await act(db); }
        await Db(db => db.Database.MigrateAsync());
        ServiceProvider Services() => new ServiceCollection().AddScoped(_ => new SwoovrDbContext(options)).AddSingleton<IBillingProvider>(provider).AddSingleton<TimeProvider>(clock)
            .AddSingleton<IBillingEventVerifier>(new StripeEventVerifier(Secret, BillingEnvironment.Test)).AddScoped<BillingInbox>().AddScoped<BillingOperations>().AddScoped<BillingSync>()
            .AddScoped<IBillingJobHandler, SettleOperationHandler>().AddScoped<IBillingJobHandler, BillingEventHandler>().AddScoped<IBillingJobHandler, SyncSubscriptionHandler>()
            .AddScoped<BillingJobRunner>().AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>)).BuildServiceProvider();
        await using var services = Services();
        async Task<int> Post(string body, string? signature)
        {
            await using var scope = services.CreateAsyncScope(); var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body)); if (signature is not null) http.Request.Headers["Stripe-Signature"] = signature;
            return ((IStatusCodeHttpResult)await BillingWebhookEndpoints.AcceptAsync(http.Request, scope.ServiceProvider, NullLoggerFactory.Instance, default)).StatusCode ?? 0;
        }
        string Event(string type, string subject, string? id = null, bool live = false) => JsonSerializer.Serialize(new { id = id ?? "evt_" + Guid.NewGuid().ToString("N"), @object = "event", type, livemode = live, created = clock.Now.ToUnixTimeSeconds(), data = new { @object = new { id = subject } } });
        string Sign(string body, string secret = Secret, long ago = 0) => EventUtility.GenerateSignatureHeader(body, secret, clock.Now.ToUnixTimeSeconds() - ago);
        Task<int> Send(string type, string subject) { var body = Event(type, subject); return Post(body, Sign(body)); }
        async Task Work() { while (true) { await using var scope = services.CreateAsyncScope(); if (await scope.ServiceProvider.GetRequiredService<BillingJobRunner>().RunDueAsync(50, default) == 0) return; } }

        async Task<(Guid Account, string Customer)> Member()
        {
            var account = new Account { Id = Guid.NewGuid(), Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active, CreatedAt = clock.Now, LastSeenAt = clock.Now };
            var customer = new BillingCustomer { Id = Guid.NewGuid(), AccountId = account.Id, Environment = BillingEnvironment.Test, ProviderCustomerId = "cus_" + account.Id.ToString("N"), CreatedAt = clock.Now };
            await Db(async db => { db.Add(account); await db.SaveChangesAsync(); db.Add(customer); await db.SaveChangesAsync(); });
            return (account.Id, customer.ProviderCustomerId);
        }
        ProviderInvoicePayment Paid(string reference, PlanPrice plan) { return new(reference, plan.Price, new(0, "AUD"), new(0, "AUD"), clock.Now); }
        string Bought(string customer, PlanPrice plan, BillingState state = BillingState.Active, bool paid = true)
        {
            var id = "sub_" + Guid.NewGuid().ToString("N"); var pi = "pi_" + id;
            provider.Subscriptions[id] = new(id, customer, state.ToString().ToLowerInvariant(), state, true, clock.Now, null, "price_" + plan.Key, plan, paid ? [Paid(pi, plan)] : []) { PaidThrough = paid ? plan.Interval == BillingInterval.Year ? clock.Now.AddYears(1) : clock.Now.AddMonths(1) : null };
            provider.Payments[pi] = new(pi, customer, new(plan.Price, 1m), [], []);
            provider.Subjects[id] = new(SubscriptionId: id); provider.Subjects["ch_" + id] = new(PaymentReference: pi);
            return id;
        }
        void Now(string id, Func<ProviderSubscription, ProviderSubscription> change) => provider.Subscriptions[id] = change(provider.Subscriptions[id]);
        async Task<PlanTier> Tier(Guid account, DateTimeOffset? at = null) { var tier = PlanTier.Free; await Db(async db => tier = EntitlementPolicy.Effective(await db.Entitlements.Where(e => e.AccountId == account).ToListAsync(), false, at ?? clock.Now)); return tier; }
        async Task<int> Count<T>(System.Linq.Expressions.Expression<Func<T, bool>> which) where T : class { var n = 0; await Db(async db => n = await db.Set<T>().CountAsync(which)); return n; }
        var plus = PlanPrices.Find(PlanTier.Plus, BillingInterval.Month)!; var premiumYear = PlanPrices.Find(PlanTier.Premium, BillingInterval.Year)!;

        // Who gets in.
        var (ann, annCustomer) = await Member(); var annSub = Bought(annCustomer, plus); var genuine = Event("customer.subscription.created", annSub);
        Check("an unsigned, forged, altered, old or live event is refused", await Post(genuine, null) == 400 && await Post(genuine, Sign(genuine, "whsec_other")) == 400 && await Post(genuine + " ", Sign(genuine)) == 400
            && await Post(genuine, Sign(genuine, ago: 301)) == 400 && await Post(Event("invoice.paid", annSub, live: true), Sign(Event("invoice.paid", annSub, live: true))) == 400);
        Check("so is a signed one that isn't an event", await Post("[]", Sign("[]")) == 400 && await Post("{}", Sign("{}")) == 400 && await Post("words", Sign("words")) == 400);
        Check("and one too large", await Post(new string('x', BillingWebhookEndpoints.MaxBytes + 1), "t=1,v1=x") == 413);
        await Work();
        Check("none of them left anything or gave a plan", await Count<BillingEvent>(_ => true) == 0 && await Tier(ann) == PlanTier.Free);
        Check("a kind we don't use is answered and dropped", await Send("customer.updated", annCustomer) == 200 && await Count<BillingEvent>(_ => true) == 0);

        // Paying gives the plan, once.
        Check("a genuine event is answered at once, before anything else happens", await Post(genuine, Sign(genuine)) == 200 && await Tier(ann) == PlanTier.Free);
        Check("the same event again is answered and not kept", await Post(genuine, Sign(genuine)) == 200 && await Count<BillingEvent>(_ => true) == 1);
        await Work();
        Check("a confirmed payment gives the plan", await Tier(ann) == PlanTier.Plus);
        await Send("invoice.paid", annSub); await Send("checkout.session.completed", annSub); await Send("customer.subscription.updated", annSub); await Work();
        Check("more events about it change nothing", await Count<Entitlement>(e => e.AccountId == ann) == 1 && await Count<FinancialEntry>(e => e.AccountId == ann) == 1 && await Count<BillingSubscription>(s => s.AccountId == ann) == 1);
        await Db(async db =>
        {
            var entry = await db.FinancialEntries.SingleAsync(e => e.AccountId == ann); var plan = await db.Entitlements.SingleAsync(e => e.AccountId == ann); var row = await db.BillingSubscriptions.SingleAsync(s => s.AccountId == ann);
            Check("the ledger has the payment", entry is { AmountMinor: 7_99, Currency: "AUD", Kind: FinancialEntryKind.Payment, SettlementMinor: 7_99, SettlementRate: 1m } && entry.SubscriptionId == row.Id);
            Check("the plan ends seven days after the paid month", plan.Source == EntitlementSource.Paid && plan.EndsAt == row.PaidThrough + PaidAccess.Grace && row is { Renews: true, State: BillingState.Active, PriceMinor: 7_99 });
            Check("one audit line", await db.AuditEntries.CountAsync(a => a.Action == "plan.paid" && a.TargetId == ann.ToString()) == 1);
        });

        // No payment, no plan.
        var (bob, bobCustomer) = await Member(); var unpaid = Bought(bobCustomer, plus, BillingState.Incomplete, paid: false);
        await Send("customer.subscription.created", unpaid); await Work();
        Check("an unpaid checkout gives nothing and leaves nothing", await Tier(bob) == PlanTier.Free && await Count<BillingSubscription>(s => s.AccountId == bob) == 0);
        Now(unpaid, s => s with { State = "active", Billing = BillingState.Active }); await Send("customer.subscription.updated", unpaid); await Work();
        Check("nor does a subscription called active without a paid invoice", await Tier(bob) == PlanTier.Free);
        var strange = Bought("cus_someone_else", plus); await Send("customer.subscription.created", strange); await Work();
        Check("a customer who isn't ours is left alone", await Count<BillingSubscription>(s => s.ProviderSubscriptionId == strange) == 0 && await Count<BillingJob>(j => j.FailureCode != null) == 0);

        // Order doesn't matter: the ending arrives first, then the older "created".
        var (cat, catCustomer) = await Member(); var catSub = Bought(catCustomer, premiumYear);
        Now(catSub, s => s with { State = "canceled", Billing = BillingState.Ended, Renews = false, EndedAt = clock.Now.AddMinutes(1) });
        clock.Now = clock.Now.AddMinutes(2);
        await Send("customer.subscription.deleted", catSub); await Send("customer.subscription.created", catSub); await Work();
        Check("a late 'created' doesn't bring back an ended plan", await Tier(cat) == PlanTier.Free && await Count<FinancialEntry>(e => e.AccountId == cat) == 1);

        // Two workers, and a change while one of them is reading.
        var (dee, deeCustomer) = await Member(); var deeSub = Bought(deeCustomer, premiumYear);
        for (var i = 0; i < 4; i++) await Send("customer.subscription.updated", deeSub);
        var reads = 0; provider.Reading = () => { if (Interlocked.Increment(ref reads) == 3) Now(deeSub, s => s with { Renews = false }); return Task.CompletedTask; };
        await Task.WhenAll(Work(), Work(), Work()); provider.Reading = null;
        Check("several workers end with the newest state, once", await Tier(dee) == PlanTier.Premium && await Count<Entitlement>(e => e.AccountId == dee) == 1 && await Count<BillingSubscription>(s => s.AccountId == dee && !s.Renews) == 1 && await Count<FinancialEntry>(e => e.AccountId == dee) == 1);
        Check("cancelled at the end of the year: kept exactly until then", await Tier(dee, clock.Now.AddYears(1).AddDays(-1)) == PlanTier.Premium && await Tier(dee, clock.Now.AddYears(1)) == PlanTier.Free);

        // Renewal: paid, failed, given up.
        clock.Now = clock.Now.AddMonths(1); Check("while a renewal is on its way the plan stays", await Tier(ann) == PlanTier.Plus);
        provider.Payments["pi_renewal"] = new("pi_renewal", annCustomer, null, [], []);
        Now(annSub, s => s with { Payments = [.. s.Payments, Paid("pi_renewal", plus)], PaidThrough = clock.Now.AddMonths(1) });
        await Send("invoice.paid", annSub); await Work();
        Check("a paid renewal moves the end and is entered once", await Tier(ann, clock.Now.AddMonths(1)) == PlanTier.Plus && await Count<FinancialEntry>(e => e.AccountId == ann) == 2 && await Count<Entitlement>(e => e.AccountId == ann) == 1);
        clock.Now = clock.Now.AddMonths(1); Now(annSub, s => s with { State = "past_due", Billing = BillingState.PastDue });
        await Send("invoice.payment_failed", annSub); await Work();
        Check("a failed renewal keeps the plan for seven days, no longer", await Tier(ann, clock.Now.AddDays(6)) == PlanTier.Plus && await Tier(ann, clock.Now.AddDays(8)) == PlanTier.Free);
        clock.Now = clock.Now.AddDays(3); Now(annSub, s => s with { State = "canceled", Billing = BillingState.Ended, Renews = false, EndedAt = clock.Now });
        await Send("customer.subscription.deleted", annSub); await Work();
        Check("when the provider gives up it ends at once", await Tier(ann) == PlanTier.Free);
        var again = Bought(annCustomer, premiumYear); await Send("customer.subscription.created", again); await Work();
        Check("and the member can buy again", await Tier(ann) == PlanTier.Premium);

        // Things only a person can sort out.
        var double_ = Bought(annCustomer, plus); await Send("customer.subscription.created", double_); await Work();
        Check("a second current subscription is held for staff, and changes nothing", await Count<BillingJob>(j => j.FailureCode == "second-subscription") == 1 && await Tier(ann) == PlanTier.Premium);
        var (eve, eveCustomer) = await Member(); var odd = Bought(eveCustomer, plus); Now(odd, s => s with { Plan = null }); await Send("customer.subscription.created", odd); await Work();
        Check("a price that isn't ours gives nothing and is held for staff", await Tier(eve) == PlanTier.Free && await Count<BillingJob>(j => j.FailureCode == "unknown-price") == 1);

        // Refunds and disputes.
        var (fay, fayCustomer) = await Member(); var faySub = Bought(fayCustomer, premiumYear); var fayPayment = "pi_" + faySub;
        provider.Payments[fayPayment] = provider.Payments[fayPayment] with { Refunds = [new("re_1", new(20_00, "AUD"), clock.Now)] };
        await Send("charge.refunded", "ch_" + faySub); await Work();
        Check("a refund seen before its payment waits", await Count<FinancialEntry>(e => e.AccountId == fay) == 0 && await Count<BillingJob>(j => j.FailureCode == "payment-not-recorded" && j.CompletedAt == null) == 1);
        await Send("customer.subscription.created", faySub); await Work(); clock.Now = clock.Now.AddMinutes(2); await Work();
        Check("then both are entered once", await Count<FinancialEntry>(e => e.AccountId == fay && e.Kind == FinancialEntryKind.Refund && e.AmountMinor == -20_00) == 1 && await Count<BillingJob>(j => j.FailureCode == "payment-not-recorded") == 0);
        Check("a part refund doesn't end the plan", await Tier(fay) == PlanTier.Premium);
        provider.Payments[fayPayment] = provider.Payments[fayPayment] with { Disputes = [new("dp_1", new(149_99, "AUD"), clock.Now, false)] };
        await Send("charge.dispute.created", "ch_" + faySub); await Send("charge.dispute.funds_withdrawn", "ch_" + faySub); await Work();
        Check("a dispute takes the plan away and stops the renewal, once", await Tier(fay) == PlanTier.Free && await Count<BillingOperation>(o => o.AccountId == fay && o.Kind == SetRenewal.Name && o.State == BillingOperationState.Applied) == 1 && await Count<FinancialEntry>(e => e.AccountId == fay && e.Kind == FinancialEntryKind.Dispute) == 1);
        await Db(async db => Check("the account itself is untouched", await db.Accounts.AnyAsync(a => a.Id == fay && a.Status == AccountStatus.Active) && !await db.Sanctions.AnyAsync(s => s.AccountId == fay)));
        Now(faySub, s => s with { Renews = false });
        provider.Payments[fayPayment] = provider.Payments[fayPayment] with { Disputes = [new("dp_1", new(149_99, "AUD"), clock.Now, true)] };
        await Send("charge.dispute.closed", "ch_" + faySub); await Work();
        Check("a won dispute gives the plan back", await Tier(fay) == PlanTier.Premium && await Count<FinancialEntry>(e => e.AccountId == fay && e.Kind == FinancialEntryKind.DisputeReversal) == 1);

        // The provider is down, or an event never came.
        var (gus, gusCustomer) = await Member(); var gusSub = Bought(gusCustomer, plus);
        provider.Reading = () => throw new HttpRequestException("fictional outage");
        await Send("customer.subscription.created", gusSub); await Work();
        Check("an outage keeps plans already paid for", await Tier(fay) == PlanTier.Premium && await Tier(gus) == PlanTier.Free);
        provider.Reading = null; clock.Now = clock.Now.AddMinutes(1); await Work();
        Check("and the event is handled afterwards", await Tier(gus) == PlanTier.Plus);
        clock.Now = clock.Now.AddMonths(1).AddDays(1); provider.Payments["pi_missed"] = new("pi_missed", gusCustomer, null, [], []);
        Now(gusSub, s => s with { Payments = [.. s.Payments, Paid("pi_missed", plus)], PaidThrough = clock.Now.AddMonths(1) });
        await Db(async db => { Check("a renewal without an event is looked for", await SyncSubscriptionHandler.AddDueAsync(db, provider, clock.Now, default) >= 1); Check("once", await SyncSubscriptionHandler.AddDueAsync(db, provider, clock.Now, default) == 0); });
        await Work(); Check("and found", await Tier(gus, clock.Now.AddDays(20)) == PlanTier.Plus);

        // Refunds and disputes whose own events never came (PR 961 review).
        var (hal, halCustomer) = await Member(); var halSub = Bought(halCustomer, plus);
        await Send("customer.subscription.created", halSub); await Work();
        var halPayment = provider.Subscriptions[halSub].Payments[0].Reference;
        async Task Later() { clock.Now = clock.Now.AddHours(25); await Db(async db => await SyncSubscriptionHandler.AddDueAsync(db, provider, clock.Now, default)); await Work(); }
        provider.Payments[halPayment] = provider.Payments[halPayment] with { Refunds = [new("re_missed", new(1_00, "AUD"), clock.Now)], Disputes = [new("dp_missed", new(6_99, "AUD"), clock.Now, false)] };
        await Later();
        Check("a missed refund and dispute are found, and the plan is taken away", await Tier(hal) == PlanTier.Free && await Count<FinancialEntry>(e => e.AccountId == hal && e.Kind == FinancialEntryKind.Refund && e.AmountMinor == -1_00) == 1 && await Count<BillingOperation>(o => o.AccountId == hal && o.Kind == SetRenewal.Name && o.State == BillingOperationState.Applied) == 1);
        provider.Payments[halPayment] = provider.Payments[halPayment] with { Disputes = [new("dp_missed", new(6_99, "AUD"), clock.Now, true)] };
        await Later(); Check("a missed win gives the plan back", await Tier(hal) == PlanTier.Plus);
        await Later(); Check("reading again enters nothing twice", await Count<FinancialEntry>(e => e.AccountId == hal) == 4);

        // Beside a grant, and after the account is deleted.
        await Db(async db => { db.Entitlements.Add(new Entitlement { Id = Guid.NewGuid(), AccountId = gus, Tier = PlanTier.Premium, Source = EntitlementSource.AdminGrant, StartsAt = clock.Now, EndsAt = clock.Now.AddDays(5), Reason = "Fictional grant", CreatedAt = clock.Now }); await db.SaveChangesAsync(); });
        Check("the higher of a grant and a paid plan counts", await Tier(gus) == PlanTier.Premium && await Tier(gus, clock.Now.AddDays(6)) == PlanTier.Plus);
        await Db(async db => { await db.Entitlements.Where(e => e.AccountId == gus).ExecuteDeleteAsync(); await db.Accounts.Where(a => a.Id == gus).ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, AccountStatus.Deleted)); });
        await Send("customer.subscription.updated", gusSub); await Work();
        Check("a deleted account gets no plan back, and its ledger stays", await Count<Entitlement>(e => e.AccountId == gus) == 0 && await Count<FinancialEntry>(e => e.AccountId == gus) == 2);
        // The same after the subscription has ended (D573).
        var (ivy, ivyCustomer) = await Member(); var ivySub = Bought(ivyCustomer, plus);
        await Send("customer.subscription.created", ivySub); await Work();
        var ivyPayment = provider.Subscriptions[ivySub].Payments[0].Reference;
        Now(ivySub, s => s with { State = "canceled", Billing = BillingState.Ended, Renews = false, EndedAt = clock.Now });
        await Send("customer.subscription.deleted", ivySub); await Work();
        Check("an ended subscription gives nothing", await Tier(ivy) == PlanTier.Free);
        provider.Payments[ivyPayment] = provider.Payments[ivyPayment] with { Refunds = [new("re_ended", new(2_00, "AUD"), clock.Now)], Disputes = [new("dp_ended", new(5_99, "AUD"), clock.Now, false)] };
        var ivyRow = Guid.Empty; await Db(async db => ivyRow = await db.BillingSubscriptions.Where(s => s.ProviderSubscriptionId == ivySub).Select(s => s.Id).SingleAsync());
        Task<int> Looks() => Count<BillingJob>(j => j.Kind == SyncSubscriptionHandler.Name && j.SubjectId == ivyRow);
        var looked = await Looks(); await Later(); Check("an ended subscription isn't read every day", await Looks() == looked);
        async Task Week() { clock.Now = clock.Now.AddDays(7).AddHours(1); await Db(async db => await SyncSubscriptionHandler.AddDueAsync(db, provider, clock.Now, default)); await Work(); }
        await Week();
        Check("but each week, so its missed refund and dispute are found", await Looks() == looked + 1 && await Count<FinancialEntry>(e => e.AccountId == ivy && e.Kind == FinancialEntryKind.Refund && e.AmountMinor == -2_00) == 1 && await Count<FinancialEntry>(e => e.AccountId == ivy && e.Kind == FinancialEntryKind.Dispute) == 1);
        provider.Payments[ivyPayment] = provider.Payments[ivyPayment] with { Disputes = [new("dp_ended", new(5_99, "AUD"), clock.Now, true)] };
        await Week(); Check("a won dispute is entered and gives no plan back", await Count<FinancialEntry>(e => e.AccountId == ivy && e.Kind == FinancialEntryKind.DisputeReversal) == 1 && await Tier(ivy) == PlanTier.Free);
        clock.Now = clock.Now.AddDays(220); looked = await Looks(); await Week();
        Check("and no longer once 180 days have passed", await Looks() == looked);

        async Task<bool> Refused(string sql) { try { await Db(async db => await db.Database.ExecuteSqlRawAsync(sql)); return false; } catch (PostgresException) { return true; } }
        Check("the database refuses a paid plan without its subscription", await Refused($"UPDATE entitlements SET billing_subscription_id = NULL WHERE account_id = '{fay}'") && await Refused($"UPDATE entitlements SET ends_at = NULL WHERE account_id = '{fay}'"));
    }
}
