using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 790 (D564) on real PostgreSQL, fictional ids only, in a database of its own: the billing tables join a database that
/// already has members; test and live never mix; the database itself refuses to change, remove or duplicate a ledger entry;
/// the ledger outlives a deleted account; and rolling back is refused once the ledger holds anything.
/// </summary>
static class BillingRecordPersistenceChecks
{
    private const string Before = "20261227111729_FoundingPlusEnd";

    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_billing_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(original) { Database = name, Pooling = false }.ConnectionString;
            await RunAsync(new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(connection).Options, check);
        }
        finally { await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync(); }
    }

    private static async Task RunAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = PgClock.UtcNow;
        Guid member = Guid.NewGuid(), other = Guid.NewGuid(), grant = Guid.NewGuid();
        async Task Db(Func<SwoovrDbContext, Task> act) { await using var db = new SwoovrDbContext(options); await act(db); }
        async Task Add(params object[] rows) => await Db(async db => { db.AddRange(rows); await db.SaveChangesAsync(); });
        async Task<bool> Refused(Func<Task> act) { try { await act(); return false; } catch (Exception e) when (e is DbUpdateException or PostgresException) { return true; } }
        Task Sql(string text) => Db(async db => await db.Database.ExecuteSqlRawAsync(text));

        // A database from before this change, with a member and a plan.
        await Db(db => db.GetService<IMigrator>().MigrateAsync(Before));
        await Add(new Account { Id = member, Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = member.ToString(), Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        // In plain SQL, because today's model has columns that this older schema doesn't.
        await Db(async db => await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO entitlements (id, account_id, tier, source, starts_at, ends_at, reason, created_at) VALUES ({grant}, {member}, 'Plus', 'AdminGrant', {now}, {now.AddDays(30)}, 'Fictional grant', {now})"));
        await Db(db => db.Database.MigrateAsync());
        await Db(async db => check("D564 upgrading keeps existing members and plans", await db.Accounts.AnyAsync(a => a.Id == member) && await db.Entitlements.AnyAsync(e => e.Id == grant && e.Tier == PlanTier.Plus)));
        await Db(db => db.GetService<IMigrator>().MigrateAsync(Before));
        await Db(async db => check("D564 an empty billing schema rolls back cleanly", await db.Entitlements.AnyAsync(e => e.Id == grant)));
        await Db(db => db.Database.MigrateAsync());

        BillingCustomer Customer(Guid account, string id, BillingEnvironment environment = BillingEnvironment.Test) => new() { Id = Guid.NewGuid(), AccountId = account, Provider = BillingProvider.Stripe, Environment = environment, ProviderCustomerId = id, CreatedAt = now };
        BillingSubscription Subscription(BillingCustomer c, string id, BillingState state = BillingState.Active, BillingEnvironment? environment = null, PlanTier tier = PlanTier.Plus) => new()
        {
            Id = Guid.NewGuid(), CustomerId = c.Id, AccountId = c.AccountId, Provider = c.Provider, Environment = environment ?? c.Environment, ProviderSubscriptionId = id, ProviderPriceId = "price_fictional",
            Tier = tier, Interval = BillingInterval.Month, Currency = "AUD", PriceMinor = 799, ProviderState = "active", State = state, Renews = true, PaidThrough = now.AddMonths(1), CreatedAt = now, UpdatedAt = now,
        };
        var customer = Customer(member, "cus_a");
        await Add(customer);
        check("D564 one customer per member, provider and environment", await Refused(() => Add(Customer(member, "cus_b"))));
        check("D564 a provider customer belongs to one member", await Refused(() => Add(Customer(other, "cus_a"))));
        var live = Customer(member, "cus_a", BillingEnvironment.Live);
        await Add(live);
        check("D564 test and live customers are separate", true);
        check("D564 a customer needs a provider id", await Refused(() => Add(Customer(other, " "))));

        var subscription = Subscription(customer, "sub_a");
        await Add(subscription);
        check("D564 one current subscription per customer", await Refused(() => Add(Subscription(customer, "sub_b"))) && await Refused(() => Add(Subscription(customer, "sub_b", BillingState.PastDue))));
        await Add(Subscription(customer, "sub_old", BillingState.Ended));
        check("D564 a provider subscription is recorded once", await Refused(() => Add(Subscription(customer, "sub_a", BillingState.Ended))));
        check("D564 a live subscription can't use a test customer", await Refused(() => Add(Subscription(customer, "sub_c", BillingState.Ended, BillingEnvironment.Live))));
        check("D564 a paid subscription is never Free", await Refused(() => Add(Subscription(live, "sub_free", tier: PlanTier.Free))));
        await using (var first = new SwoovrDbContext(options)) await using (var second = new SwoovrDbContext(options))
        {
            var a = await first.BillingSubscriptions.SingleAsync(s => s.Id == subscription.Id); var b = await second.BillingSubscriptions.SingleAsync(s => s.Id == subscription.Id);
            a.Renews = false; await first.SaveChangesAsync();
            b.State = BillingState.PastDue;
            check("D564 a change from a stale read is refused", await Refused(() => second.SaveChangesAsync()));
        }

        Money Aud(long minor) => new(minor, "AUD");
        FinancialEntry Pay(BillingCustomer c, string reference, BillingSubscription? s = null) => FinancialEntry.Payment(c, s, Aud(799), Aud(73), Aud(0), reference, now, now, new Settlement(Aud(799), 1m));
        FinancialEntry Refund(FinancialEntry p, string reference, long amount = -799) => FinancialEntry.Linked(FinancialEntryKind.Refund, p, Aud(amount), Aud(0), reference, now, now);
        var paid = Pay(customer, "in_a", subscription);
        await Add(paid);
        var refund = Refund(paid, "re_a");
        await Add(refund);
        await Db(async db =>
        {
            var rows = await db.FinancialEntries.AsNoTracking().Where(e => e.CustomerId == customer.Id).ToListAsync();
            check("D564 a refund leaves the payment as it was", rows.Count == 2 && rows.Sum(e => e.AmountMinor) == 0 && rows.Single(e => e.Id == paid.Id) is { AmountMinor: 799, TaxMinor: 73, SettlementRate: 1m });
        });
        check("D564 a provider transaction is recorded once", await Refused(() => Add(Pay(customer, "in_a"))));
        var race = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Refused(() => Add(Pay(customer, "in_race")))));
        check("D564 six simultaneous copies leave one entry", race.Count(refused => !refused) == 1);
        await Add(Pay(live, "in_a"));
        check("D564 the same reference may exist in test and live", true);

        check("D564 the database refuses to change an entry", await Refused(() => Sql("UPDATE billing_entries SET amount_minor = 1 WHERE provider_reference = 'in_a'")));
        check("D564 the database refuses to delete an entry", await Refused(() => Sql("DELETE FROM billing_entries WHERE provider_reference = 'in_race'")));
        check("D564 the database refuses to empty the ledger", await Refused(() => Sql("TRUNCATE billing_entries")) && await Refused(() => Sql("TRUNCATE billing_customers CASCADE")));
        check("D564 a customer with entries can't be deleted or moved", await Refused(() => Sql("DELETE FROM billing_customers")) && await Refused(() => Sql($"UPDATE billing_customers SET account_id = '{other}'")));
        async Task<bool> Raw(string columns, string values) => await Refused(() => Sql($"""
            INSERT INTO billing_entries (id, customer_id, account_id, provider, environment, provider_reference, occurred_at, recorded_at, tax_minor, discount_minor, {columns})
            VALUES (gen_random_uuid(), '{customer.Id}', '{member}', 'Stripe', 'Test', gen_random_uuid()::text, now(), now(), 0, 0, {values})
            """));
        check("D564 the database accepts a plain payment (the refusals below are about their one difference)", !await Raw("kind, currency, amount_minor", "'Payment', 'AUD', 5"));
        check("D564 the database refuses a refund with no payment", await Raw("kind, currency, amount_minor", "'Refund', 'AUD', -5"));
        check("D564 the database refuses a refund that adds money", await Raw("kind, currency, amount_minor, original_entry_id", $"'Refund', 'AUD', 5, '{paid.Id}'"));
        check("D564 the database refuses a negative payment", await Raw("kind, currency, amount_minor", "'Payment', 'AUD', -5"));
        check("D564 the database refuses a malformed currency", await Raw("kind, currency, amount_minor", "'Payment', 'aud', 5"));
        check("D564 the database refuses half a settlement", await Raw("kind, currency, amount_minor, settlement_currency", "'Payment', 'AUD', 5, 'AUD'"));
        var livePaid = Pay(live, "in_live"); await Add(livePaid);
        check("D564 a test refund can't point at a live payment", await Raw("kind, currency, amount_minor, original_entry_id", $"'Refund', 'AUD', -5, '{livePaid.Id}'"));

        await Db(async db => check("D564 the account row can go", await db.Accounts.Where(a => a.Id == member).ExecuteDeleteAsync() == 1));
        await Db(async db => check("D564 the ledger outlives the account, by id only", await db.FinancialEntries.CountAsync(e => e.AccountId == member) >= 5 && await db.BillingCustomers.CountAsync(c => c.AccountId == member) == 2));
        check("D564 rolling back is refused once the ledger holds anything", await Refused(() => Db(db => db.GetService<IMigrator>().MigrateAsync(Before))));
        await Db(async db => check("D564 the refused rollback removed nothing", await db.FinancialEntries.AnyAsync(e => e.Id == paid.Id)));
    }
}
