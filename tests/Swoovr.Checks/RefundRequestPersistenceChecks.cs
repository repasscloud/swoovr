using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Swoovr.Api.Accounts;
using Swoovr.Api.Auth;
using Swoovr.Api.Billing;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>#797 (D568; B069–B074, B117, B136): refunds asked for and decided through the staff API on real PostgreSQL, in a database of its own.</summary>
static class RefundRequestPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_refunds_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        try
        {
            // Not pooled, so the database can be dropped; several requests still run at once on their own connections.
            var connection = new NpgsqlConnectionStringBuilder(original) { Database = name, Pooling = false }.ConnectionString;
            await RunAsync(new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(connection).Options, check);
        }
        finally { await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync(); }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider { public DateTimeOffset Now = now; public override DateTimeOffset GetUtcNow() => Now; }

    private static async Task RunAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        void Check(string what, bool ok) => check("D568 " + what, ok);
        async Task Db(Func<SwoovrDbContext, Task> act) { await using var db = new SwoovrDbContext(options); await act(db); }
        await Db(async db =>
        {
            await db.Database.MigrateAsync();
            await db.GetService<IMigrator>().MigrateAsync((await db.Database.GetAppliedMigrationsAsync()).Last(m => m.EndsWith("_BillingPermissions")));
            await db.Database.MigrateAsync();
        });
        Check("empty tables roll back and return", true);

        var clock = new Clock(PgClock.UtcNow); var keycloak = new KeycloakOptions { BaseUrl = "https://auth.example.test" }; var issuer = keycloak.Issuer(keycloak.StaffRealm);
        var on = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Staff:LocalPasswords"] = "true", ["Billing:Enabled"] = "true" }).Build();
        var off = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Staff:LocalPasswords"] = "true" }).Build();
        Account Staff(bool root = false) => new() { Id = Guid.NewGuid(), Issuer = issuer, Subject = Guid.NewGuid().ToString(), Realm = AccountRealm.Staff, Status = AccountStatus.Active, IsRootAdmin = root, CreatedAt = clock.Now, LastSeenAt = clock.Now };
        Account root = Staff(true), clerk = Staff(), clerkApprover = Staff(), approver = Staff(), reader = Staff(), support = Staff(), adminOnly = Staff();
        RoleGrant Grant(Account a, AccountRole role, BillingPermission? p = null) => new() { Id = Guid.NewGuid(), AccountId = a.Id, Role = role, BillingPermissions = p, GrantedAt = clock.Now };
        const BillingPermission both = BillingPermission.Refunds | BillingPermission.ApproveRefunds;
        await Db(async db =>
        {
            db.Accounts.AddRange(root, clerk, clerkApprover, approver, reader, support, adminOnly);
            db.RoleGrants.AddRange(Grant(root, AccountRole.Billing, both), Grant(clerk, AccountRole.Billing, BillingPermission.Refunds), Grant(clerkApprover, AccountRole.Billing, both), Grant(approver, AccountRole.Billing, BillingPermission.ApproveRefunds),
                Grant(reader, AccountRole.Billing), Grant(support, AccountRole.Support), Grant(adminOnly, AccountRole.Admin));
            await db.SaveChangesAsync();
        });

        ClaimsPrincipal User(Account a, int minutesAgo = 0) => new(new ClaimsIdentity([new("iss", issuer), new("sub", a.Subject), new("email_verified", "true"), new("auth_time", clock.Now.AddMinutes(-minutesAgo).ToUnixTimeSeconds().ToString()),
            new("iat", clock.Now.ToUnixTimeSeconds().ToString()), new("amr", "pwd"), new("amr", "otp"), new("sid", "refunds-" + a.Id), new("azp", "swoovr-admin-web")], "checks"));
        async Task<IResult> Call(Func<AccountResolver, Task<IResult>> run, IConfiguration? config = null)
        {
            await using var own = new SwoovrDbContext(options);
            using var services = new ServiceCollection().AddSingleton(own).AddSingleton(config ?? on).AddSingleton<TimeProvider>(clock).AddSingleton<IBillingProvider>(new FakeBillingProvider()).BuildServiceProvider();
            return await run(new AccountResolver(services, keycloak, new SessionEvidencePolicy(new()), clock, config ?? on, new DevEnvironment(), NullLogger<AccountResolver>.Instance));
        }
        Task<IResult> Ask(Account who, FinancialEntry payment, long amount, Guid? id = null, string reason = "goodwill", string number = "120045", int minutesAgo = 0, bool confirm = true, IConfiguration? config = null) =>
            Call(r => BillingStaffEndpoints.AskAsync(new(id ?? Guid.NewGuid(), payment.Id, amount, reason, number, confirm), User(who, minutesAgo), r, clock, CancellationToken.None), config);
        Task<IResult> Approve(Account who, Guid id, int minutesAgo = 0) => Call(r => BillingStaffEndpoints.ApproveAsync(id, new("reviewed", true), User(who, minutesAgo), r, clock, CancellationToken.None));
        Task<IResult> Reject(Account who, Guid id) => Call(r => BillingStaffEndpoints.RejectAsync(id, new("not-due", true), User(who), r, clock, CancellationToken.None));
        Task<IResult> Withdraw(Account who, Guid id) => Call(r => BillingStaffEndpoints.WithdrawAsync(id, new("asked-in-error", true), User(who), r, clock, CancellationToken.None));
        RefundRequestView View(IResult result) => (RefundRequestView)((IValueHttpResult)result).Value!;
        async Task<FinancialEntry> Pay(long amount, Guid? member = null, string currency = "AUD", Settlement? settlement = null)
        {
            var account = member ?? Guid.NewGuid(); FinancialEntry? payment = null;
            await Db(async db =>
            {
                var customer = await db.BillingCustomers.SingleOrDefaultAsync(c => c.AccountId == account) ?? db.BillingCustomers.Add(new BillingCustomer { Id = Guid.NewGuid(), AccountId = account, Environment = BillingEnvironment.Test, ProviderCustomerId = "cus_" + account.ToString("N"), CreatedAt = clock.Now }).Entity;
                payment = FinancialEntry.Payment(customer, null, new(amount, currency), new(0, currency), new(0, currency), "in_" + Guid.NewGuid().ToString("N"), clock.Now, clock.Now, settlement);
                db.Add(payment); await db.SaveChangesAsync();
            });
            return payment!;
        }

        // What #798 will leave behind once a request was sent: its operation and the ledger entry.
        async Task Sent(RefundRequestView request, FinancialEntry payment)
        {
            var command = new RefundPayment(payment.ProviderReference, request.AmountMinor, payment.Currency, false); var reference = "re_" + request.Id.ToString("N");
            await Db(async db =>
            {
                db.Add(new BillingOperation { Id = request.Id, AccountId = payment.AccountId, Environment = BillingEnvironment.Test, Kind = command.Kind, Payload = command.Payload(), Fingerprint = command.Fingerprint(), State = BillingOperationState.Applied, Attempts = 1, ProviderReference = reference, CreatedAt = clock.Now, UpdatedAt = clock.Now, CompletedAt = clock.Now });
                db.Add(FinancialEntry.Linked(FinancialEntryKind.Refund, payment, new(-request.AmountMinor, payment.Currency), new(0, payment.Currency), reference, clock.Now, clock.Now)); await db.SaveChangesAsync();
            });
        }

        // Who may do it at all.
        var first = await Pay(79_99);
        Check("switched off, the routes don't exist", Status(await Ask(clerk, first, 1_00, config: off)) == 404);
        foreach (var (who, what) in new[] { (reader, "a Billing reader"), (approver, "an approver without the asking permission"), (support, "Support"), (adminOnly, "an admin") })
            Check($"{what} can't ask for a refund", Status(await Ask(who, first, 1_00)) == 403);
        Check("an old sign-in can't ask", Status(await Ask(clerk, first, 1_00, minutesAgo: 61)) == 403);
        Check("reading needs the Billing role", Status(await Call(r => BillingStaffEndpoints.AuditAsync(null, null, User(support), r, CancellationToken.None))) == 403
            && Status(await Call(r => BillingStaffEndpoints.ListAsync(null, null, null, User(adminOnly), r, CancellationToken.None))) == 403);
        Check("no reason, case or confirmation, no refund", Status(await Ask(clerk, first, 1_00, reason: "")) == 400 && Status(await Ask(clerk, first, 1_00, reason: "They were upset")) == 400
            && Status(await Ask(clerk, first, 1_00, number: "")) == 400 && Status(await Ask(clerk, first, 1_00, confirm: false)) == 400);
        Check("zero, negative and too much are refused", Status(await Ask(clerk, first, 0)) == 400 && Status(await Ask(clerk, first, -5)) == 400 && Status(await Ask(clerk, first, 80_00)) == 409);
        Check("an unknown payment", Status(await Call(r => BillingStaffEndpoints.AskAsync(new(Guid.NewGuid(), Guid.NewGuid(), 1, "goodwill", "1", true), User(clerk), r, clock, CancellationToken.None))) == 404);

        // Under the limit, repeats and the payment's own total.
        var id = Guid.NewGuid();
        var small = View(await Ask(clerk, first, 60_00, id));
        Check("a small refund needs no approval", small is { State: "approved", ApprovalNeeded: false, AudMinor: 60_00, DecidedBy: null });
        Check("the same form sent twice asks once", View(await Ask(clerk, first, 60_00, id)).Id == id && Status(await Ask(clerk, first, 59_00, id)) == 409 && Status(await Ask(clerkApprover, first, 60_00, id)) == 409);
        Check("refunds asked for can't exceed the payment together", Status(await Ask(clerk, first, 20_00)) == 409);
        Check("nothing to approve on a small one", Status(await Approve(approver, id)) == 409);

        // Splitting: another payment, same member, inside 30 days.
        clock.Now = clock.Now.AddDays(29);
        var second = await Pay(79_99, first.AccountId);
        var split = View(await Ask(clerk, second, 40_01));
        Check("a second refund that passes AUD 100 in 30 days waits", split is { State: "awaitingApproval", ApprovalNeeded: true });
        Check("without the permission nobody approves", Status(await Approve(clerk, split.Id)) == 403 && Status(await Approve(reader, split.Id)) == 403 && Status(await Approve(support, split.Id)) == 403);
        Check("an old sign-in can't approve", Status(await Approve(approver, split.Id, 61)) == 403);
        var approved = View(await Approve(approver, split.Id));
        Check("another person approves", approved.State == "approved" && approved.DecidedBy == approver.Id && !approved.SoleApprover);
        Check("a decision is made once", Status(await Approve(approver, split.Id)) == 409 && Status(await Reject(approver, split.Id)) == 409);
        // Asked for on day 0 and 29, still not sent on day 60; then sent, and 31 days more.
        clock.Now = clock.Now.AddDays(31);
        var later = await Pay(79_99, first.AccountId);
        Check("a request still to be sent counts however old it is", View(await Ask(clerk, later, 1_00)).ApprovalNeeded);
        await Sent(small, first); await Sent(approved, second);
        Check("a refund sent today counts although it was asked for long ago", View(await Ask(clerk, later, 1_00)).ApprovalNeeded);
        foreach (var waiting in ((IReadOnlyList<RefundRequestView>)((IValueHttpResult)await Call(r => BillingStaffEndpoints.ListAsync("awaitingApproval", first.AccountId, null, User(clerk), r, CancellationToken.None))).Value!)) await Withdraw(clerk, waiting.Id);
        clock.Now = clock.Now.AddDays(31);
        Check("after 30 days the count starts again", !View(await Ask(clerk, later, 79_99)).ApprovalNeeded);
        Check("another member's refunds don't count", !View(await Ask(clerk, await Pay(100_00), 100_00)).ApprovalNeeded);

        // Self-approval and the owner's exception.
        var large = await Pay(149_99);
        var own = View(await Ask(clerkApprover, large, 149_99));
        Check("nobody approves or rejects their own", Status(await Approve(clerkApprover, own.Id)) == 403 && Status(await Reject(clerkApprover, own.Id)) == 403);
        Check("only the person who asked withdraws it", Status(await Withdraw(clerk, own.Id)) == 403 && View(await Withdraw(clerkApprover, own.Id)).State == "withdrawn");
        var owners = View(await Ask(root, large, 149_99));
        Check("what was withdrawn can be asked for again, and the owner can't approve alone while others can", owners.ApprovalNeeded && Status(await Approve(root, owners.Id)) == 403);
        await Db(db => db.Accounts.Where(a => a.Id == approver.Id).ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, AccountStatus.Suspended)));
        Check("one suspended approver leaves the other", Status(await Approve(root, owners.Id)) == 403);
        await Db(async db => { db.StaffExclusions.Add(new StaffExclusion { StaffAccountId = clerkApprover.Id, SubjectAccountId = large.AccountId, Reason = "Fictional", CreatedBy = root.Id, CreatedAt = clock.Now }); await db.SaveChangesAsync(); });
        Check("a conflicted approver can't decide or see it", Status(await Approve(clerkApprover, owners.Id)) == 403 && Status(await Ask(clerkApprover, large, 1)) == 403
            && ((IReadOnlyList<RefundRequestView>)((IValueHttpResult)await Call(r => BillingStaffEndpoints.ListAsync(null, null, null, User(clerkApprover), r, CancellationToken.None))).Value!).All(v => v.AccountId != large.AccountId));
        var alone = View(await Approve(root, owners.Id));
        Check("then the owner approves alone, marked as the exception", alone is { State: "approved", SoleApprover: true } && alone.DecidedBy == root.Id);
        await Db(db => db.Accounts.Where(a => a.Id == approver.Id).ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, AccountStatus.Active)));

        // Other currencies.
        Check("no rate always waits", View(await Ask(clerk, await Pay(4_99, currency: "USD"), 4_99)) is { ApprovalNeeded: true, AudMinor: null, RateSource: "unknown" });
        Check("the settlement rate is used and kept", View(await Ask(clerk, await Pay(4_99, currency: "USD", settlement: new(new(7_59, "AUD"), 1.52m)), 4_99)) is { ApprovalNeeded: false, AudMinor: 7_59, AudRate: 1.52m, RateSource: "settlement" });

        // Refunds made in the provider's dashboard, and a request that was sent.
        var elsewhere = await Pay(149_99);
        await Db(async db => { db.Add(FinancialEntry.Linked(FinancialEntryKind.Refund, elsewhere, new(-90_00, "AUD"), new(0, "AUD"), "re_dashboard", clock.Now, clock.Now)); await db.SaveChangesAsync(); });
        Check("a refund made elsewhere counts towards both limits", View(await Ask(clerk, elsewhere, 10_01)).ApprovalNeeded && Status(await Ask(clerk, elsewhere, 60_00)) == 409);
        var sent = await Pay(100_00); var sentRequest = View(await Ask(clerk, sent, 60_00));
        await Sent(sentRequest, sent);
        Check("a sent request can't be withdrawn", Status(await Withdraw(clerk, sentRequest.Id)) == 409);
        Check("a sent request counts once", View(await Ask(clerk, sent, 40_00)) is { ApprovalNeeded: false });
        var disputed = await Pay(50_00);
        await Db(async db => { db.Add(FinancialEntry.Linked(FinancialEntryKind.Dispute, disputed, new(-50_00, "AUD"), new(0, "AUD"), "dp_a", clock.Now, clock.Now)); await db.SaveChangesAsync(); });
        Check("a disputed payment can't also be refunded", Status(await Ask(clerk, disputed, 1_00)) == 409);

        await Db(async db =>
        {
            var dispute = await db.FinancialEntries.SingleAsync(e => e.OriginalEntryId == disputed.Id && e.Kind == FinancialEntryKind.Dispute);
            db.Add(FinancialEntry.Linked(FinancialEntryKind.DisputeReversal, dispute, new(20_00, "AUD"), new(0, "AUD"), "dr_a", clock.Now, clock.Now)); await db.SaveChangesAsync();
        });
        Check("only what a partly won dispute returned can be refunded", Status(await Ask(clerk, disputed, 20_01)) == 409 && Status(await Ask(clerk, disputed, 20_00)) == 200);

        // A full page of another member's newer requests, kept from this person, must not hide the older ones.
        var crowd = await Pay(5_00);
        await Db(async db =>
        {
            db.StaffExclusions.Add(new StaffExclusion { StaffAccountId = reader.Id, SubjectAccountId = crowd.AccountId, Reason = "Fictional", CreatedBy = root.Id, CreatedAt = clock.Now });
            for (var i = 0; i < BillingStaffEndpoints.PageSize; i++)
            {
                var row = new RefundRequest { Id = Guid.NewGuid(), PaymentEntryId = crowd.Id, CustomerId = crowd.CustomerId, AccountId = crowd.AccountId, Currency = "AUD", AmountMinor = 1, Reason = "goodwill", CaseNumber = "1", AudMinor = 1, AudRate = 1, State = RefundRequestState.Withdrawn, RequestedBy = clerk.Id, RequestedAt = clock.Now.AddMinutes(1), DecidedBy = clerk.Id, DecidedAt = clock.Now.AddMinutes(1) };
                db.Add(row); await db.SaveChangesAsync(); db.BillingAudit.Add(BillingAuditEntry.For(row, clerk.Id, "refund.requested", "goodwill", null, null, clock.Now)); db.BillingAudit.Add(BillingAuditEntry.For(row, clerk.Id, "refund.withdrawn", "goodwill", null, null, clock.Now));
            }
            await db.SaveChangesAsync();
        });
        var listed = (IReadOnlyList<RefundRequestView>)((IValueHttpResult)await Call(r => BillingStaffEndpoints.ListAsync(null, null, null, User(reader), r, CancellationToken.None))).Value!;
        var audited = (IReadOnlyList<BillingAuditView>)((IValueHttpResult)await Call(r => BillingStaffEndpoints.AuditAsync(null, null, User(reader), r, CancellationToken.None))).Value!;
        Check("hidden rows don't use up the page", listed.Count > 0 && audited.Count > 0 && listed.All(v => v.AccountId != crowd.AccountId) && audited.All(v => v.AccountId != crowd.AccountId));

        // The clerk may see them: 100 made at one moment and the older ones, over several pages, each exactly once.
        var pages = new List<Guid>(); Guid? after = null;
        while (true)
        {
            var next = (IReadOnlyList<RefundRequestView>)((IValueHttpResult)await Call(r => BillingStaffEndpoints.ListAsync(null, null, after, User(clerk), r, CancellationToken.None))).Value!;
            pages.AddRange(next.Select(v => v.Id)); if (next.Count < BillingStaffEndpoints.PageSize) break;
            // The first page ends in the middle of the crowd.
            after = next[pages.Count == next.Count ? 49 : ^1].Id; if (pages.Count == next.Count) pages.RemoveRange(50, pages.Count - 50);
        }
        await Db(async db => Check("pages neither skip nor repeat a request", pages.Count == pages.Distinct().Count() && pages.Count == await db.RefundRequests.CountAsync()));
        Check("an unknown or hidden place to start from is refused", Status(await Call(r => BillingStaffEndpoints.ListAsync(null, null, Guid.NewGuid(), User(clerk), r, CancellationToken.None))) == 400
            && Status(await Call(r => BillingStaffEndpoints.ListAsync(null, null, pages[0], User(reader), r, CancellationToken.None))) == 400);

        // One member's billing (D575, #803).
        Task<IResult> Member(Account who, Guid id, IConfiguration? config = null) => Call(r => BillingStaffEndpoints.MemberAsync(id, User(who), r, CancellationToken.None), config);
        Task<IResult> Find(Account who, string q) => Call(r => BillingStaffEndpoints.FindAsync(new(q), User(who), r, CancellationToken.None));
        StaffBillingView Shown(IResult result) => (StaffBillingView)((IValueHttpResult)result).Value!;
        var payer = new Account { Id = Guid.NewGuid(), Issuer = keycloak.Issuer(keycloak.MembersRealm), Subject = Guid.NewGuid().ToString(), Realm = AccountRealm.Members, Status = AccountStatus.Active, Email = "fictional.payer." + Guid.NewGuid().ToString("N")[..8] + "@example.test", CreatedAt = clock.Now, LastSeenAt = clock.Now };
        await Db(async db => { db.Accounts.Add(payer); await db.SaveChangesAsync(); });
        var bought = await Pay(7_99, payer.Id); var paidId = "sub_" + payer.Id.ToString("N");
        await Db(async db =>
        {
            BillingSubscription Row(string id, BillingState state, PlanTier tier, BillingEnvironment side, Guid customer) => new() { Id = Guid.NewGuid(), CustomerId = customer, AccountId = payer.Id, Environment = side, ProviderSubscriptionId = id, ProviderPriceId = "price", Tier = tier, Interval = BillingInterval.Month, Currency = "AUD", PriceMinor = 7_99, ProviderState = "x", State = state, Renews = state == BillingState.Active, PaidThrough = clock.Now.AddDays(9), CreatedAt = state == BillingState.Active ? clock.Now.AddDays(-9) : clock.Now, UpdatedAt = clock.Now };
            var live = new BillingCustomer { Id = Guid.NewGuid(), AccountId = payer.Id, Environment = BillingEnvironment.Live, ProviderCustomerId = "cus_live", CreatedAt = clock.Now }; db.Add(live); await db.SaveChangesAsync();
            db.AddRange(Row(paidId, BillingState.Active, PlanTier.Plus, BillingEnvironment.Test, bought.CustomerId), Row("sub_old", BillingState.Ended, PlanTier.Premium, BillingEnvironment.Test, bought.CustomerId), Row("sub_live", BillingState.Active, PlanTier.Premium, BillingEnvironment.Live, live.Id));
            db.Add(FinancialEntry.Linked(FinancialEntryKind.Refund, bought, new(-2_00, "AUD"), new(0, "AUD"), "re_shown", clock.Now.AddMinutes(1), clock.Now)); await db.SaveChangesAsync();
        });
        var full = Shown(await Member(reader, payer.Id));
        Check("the Billing role sees one member's subscriptions, payments and references, the current one first", full is { Detailed: true, Subscriptions: [{ Provider: "stripe", Tier: "plus", State: "active", AmountMinor: 7_99 }, { State: "ended" }], Customers.Count: 1, Entries: [{ Kind: "refund", AmountMinor: -2_00, Reference: "re_shown" }, { Kind: "payment", AmountMinor: 7_99 }] }
            && full.Subscriptions[0].Reference == paidId && full.Entries[0].OriginalEntryId == bought.Id);
        foreach (var (who, what) in new[] { (support, "Support"), (adminOnly, "an admin") })
            Check($"{what} sees the plan and who bills it, without amounts or references", Shown(await Member(who, payer.Id)) is { Detailed: false, Customers: [], Entries: [], Subscriptions: [{ Provider: "stripe", Tier: "plus", State: "active", Renews: true, PaidThrough: not null, AmountMinor: null, Currency: null, Reference: null, Interval: null }, _] });
        var outsider = Staff(); await Db(async db => { db.Accounts.Add(outsider); db.RoleGrants.Add(Grant(outsider, AccountRole.Business)); await db.SaveChangesAsync(); });
        Check("nobody else does, and nobody while billing is off", Status(await Member(outsider, payer.Id)) == 403 && Status(await Member(reader, payer.Id, off)) == 404 && Status(await Member(support, payer.Id, off)) == 404);
        Check("nor someone kept away from the member", Status(await Member(reader, crowd.AccountId)) == 403 && Status(await Find(reader, crowd.ProviderReference)) == 403);
        Check("a staff account and an unknown one have no billing", Status(await Member(reader, clerk.Id)) == 404 && Status(await Member(reader, Guid.NewGuid())) == 404);
        Check("a member who never paid shows as empty, and a deleted one's records stay", Shown(await Member(reader, first.AccountId)).Entries.Count > 0);
        foreach (var asked in new[] { payer.Id.ToString(), " " + payer.Email!.ToUpperInvariant() + " ", full.Customers[0].Reference, paidId, bought.ProviderReference, "re_shown" })
            Check("one exact answer for the Billing role: " + (asked.Contains('@') ? "email" : asked.Split('_')[0].Length < 5 ? asked.Split('_')[0] : "account"), ((IValueHttpResult)await Find(reader, asked)).Value is StaffBillingFound f && f.AccountId == payer.Id);
        Check("part of a reference, nothing, or the other side's finds nobody", Status(await Find(reader, "sub_")) == 404 && Status(await Find(reader, " ")) == 400 && Status(await Find(reader, "sub_live")) == 404 && Status(await Find(reader, new string('x', 300))) == 400);
        // A refund of a live payment, in the same database as the test side this host uses.
        await Db(async db =>
        {
            var live = await db.BillingCustomers.SingleAsync(c => c.AccountId == payer.Id && c.Environment == BillingEnvironment.Live);
            var paid = FinancialEntry.Payment(live, null, new(7_99, "AUD"), new(73, "AUD"), new(0, "AUD"), "in_live", clock.Now, clock.Now); db.Add(paid); await db.SaveChangesAsync();
            var row = new RefundRequest { Id = Guid.NewGuid(), PaymentEntryId = paid.Id, CustomerId = paid.CustomerId, AccountId = paid.AccountId, Currency = "AUD", AmountMinor = 1, Reason = "goodwill", CaseNumber = "1", AudMinor = 1, AudRate = 1, State = RefundRequestState.Withdrawn, RequestedBy = clerk.Id, RequestedAt = clock.Now, DecidedBy = clerk.Id, DecidedAt = clock.Now };
            db.Add(row); await db.SaveChangesAsync(); db.BillingAudit.Add(BillingAuditEntry.For(row, clerk.Id, "refund.requested", "goodwill", null, null, clock.Now)); db.BillingAudit.Add(BillingAuditEntry.For(row, clerk.Id, "refund.withdrawn", "withdrawn", RefundRequestState.AwaitingApproval, null, clock.Now)); await db.SaveChangesAsync();
        });
        Check("refund requests on the other side aren't listed", ((IReadOnlyList<RefundRequestView>)((IValueHttpResult)await Call(r => BillingStaffEndpoints.ListAsync(null, payer.Id, null, User(reader), r, CancellationToken.None))).Value!).Count == 0);
        // Two accounts can hold one email address (D55): staff must not be shown whichever comes first.
        var twin = new Account { Id = Guid.NewGuid(), Issuer = keycloak.Issuer(keycloak.MembersRealm), Subject = Guid.NewGuid().ToString(), Realm = AccountRealm.Members, Status = AccountStatus.Active, Email = payer.Email, CreatedAt = clock.Now, LastSeenAt = clock.Now };
        await Db(async db => { db.Accounts.Add(twin); await db.SaveChangesAsync(); });
        Check("an email address that two members share opens neither", Status(await Find(reader, payer.Email!)) == 409 && Status(await Find(reader, payer.Id.ToString())) == 200);
        await Db(db => db.Accounts.Where(a => a.Id == twin.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, AccountStatus.Deleted)));
        Check("a deleted account's address doesn't count", Status(await Find(reader, payer.Email!)) == 200);
        Check("only the Billing role may look up", Status(await Find(support, payer.Email!)) == 403 && Status(await Find(adminOnly, payer.Email!)) == 403);

        // At the same moment.
        var shared = await Pay(160_00);
        var racing = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Ask(clerk, shared, 40_00)));
        Check("four at once: two fit under the limit, two wait", racing.Count(r => View(r).ApprovalNeeded) == 2);
        var contested = View(racing.First(r => View(r).ApprovalNeeded));
        var decisions = await Task.WhenAll(Approve(approver, contested.Id), Reject(clerkApprover, contested.Id), Approve(root, contested.Id));
        Check("three decisions at once: one counts", decisions.Count(r => Status(r) == 200) == 1);

        // The audit.
        await Db(async db =>
        {
            var lines = await db.BillingAudit.AsNoTracking().Where(a => a.RefundRequestId == split.Id).OrderBy(a => a.Id).ToListAsync();
            Check("asking and deciding are both audited in full", lines.Count == 2 && lines[0] is { Action: "refund.requested", Before: null, After: "AwaitingApproval", AmountMinor: 40_01, Currency: "AUD", CaseNumber: "120045", Reason: "goodwill" } && lines[0].ActorAccountId == clerk.Id
                && lines[1] is { Action: "refund.approved", Before: "AwaitingApproval", After: "Approved", Reason: "reviewed", SoleApprover: false } && lines[1].ActorAccountId == approver.Id && lines.All(l => l.ProviderReference == second.ProviderReference && l.AccountId == first.AccountId));
            Check("the exception is in the audit", await db.BillingAudit.AnyAsync(a => a.RefundRequestId == owners.Id && a.Action == "refund.approved" && a.SoleApprover));
            Check("nothing refused left a line", await db.BillingAudit.CountAsync() == await db.RefundRequests.CountAsync() + await db.RefundRequests.CountAsync(r => r.DecidedBy != null));
        });
        Check("a reader sees the audit", ((IReadOnlyList<BillingAuditView>)((IValueHttpResult)await Call(r => BillingStaffEndpoints.AuditAsync(first.AccountId, null, User(reader), r, CancellationToken.None))).Value!).Count >= 3);
        async Task<bool> Refused(string sql) { try { await Db(async db => await db.Database.ExecuteSqlRawAsync(sql)); return false; } catch (PostgresException e) { return e.SqlState == "23514"; } }
        Check("the audit can't be changed, removed or emptied", await Refused("UPDATE billing_audit SET reason = 'other'") && await Refused("DELETE FROM billing_audit") && await Refused("TRUNCATE billing_audit CASCADE"));
        Check("the database refuses a self-approval too", await Refused($"UPDATE billing_refund_requests SET decided_by = requested_by WHERE id = '{split.Id}'"));
        Check("the database refuses an unapproved large one", await Refused($"UPDATE billing_refund_requests SET decided_by = NULL, decided_at = NULL WHERE id = '{split.Id}'"));
        var rolledBack = false;
        try { await Db(async db => await db.GetService<IMigrator>().MigrateAsync((await db.Database.GetAppliedMigrationsAsync()).Last(m => m.EndsWith("_BillingPermissions")))); } catch (PostgresException e) { rolledBack = e.SqlState == "23514"; }
        Check("rolling back is refused once there are records", rolledBack);
    }

    private static int? Status(IResult result) => result is Microsoft.AspNetCore.Http.HttpResults.ForbidHttpResult ? 403 : (result as IStatusCodeHttpResult)?.StatusCode;
    private sealed class DevEnvironment : IHostEnvironment { public string EnvironmentName { get; set; } = "Development"; public string ApplicationName { get; set; } = "Checks"; public string ContentRootPath { get; set; } = "/tmp"; public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider(); }
}
