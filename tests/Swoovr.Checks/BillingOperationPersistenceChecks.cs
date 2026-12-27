using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Swoovr.Api.Billing;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 790 (D565; B094, B095, B105) on real PostgreSQL with a fake provider, fictional ids only, in a database of its own:
/// saved before it is sent, one key for every attempt, an unknown result checked before any new attempt, one unfinished
/// operation per account, and no database transaction open while the provider is called.
/// </summary>
static class BillingOperationPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_billops_" + Guid.NewGuid().ToString("N");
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
        await using (var db = new SwoovrDbContext(options)) await db.Database.MigrateAsync();
        async Task<T> Db<T>(Func<SwoovrDbContext, Task<T>> act) { await using var db = new SwoovrDbContext(options); return await act(db); }
        Task<T> With<T>(IBillingProvider provider, Func<BillingOperations, Task<T>> act) => Db(db => act(new BillingOperations(db, provider, TimeProvider.System)));
        async Task<Guid> Member(AccountStatus status = AccountStatus.Active, AccountRealm realm = AccountRealm.Members)
        {
            var id = Guid.NewGuid();
            await Db(async db => { db.Accounts.Add(new Account { Id = id, Realm = realm, Issuer = "https://issuer.example.test", Subject = id.ToString(), Status = status, CreatedAt = PgClock.UtcNow, LastSeenAt = PgClock.UtcNow }); return await db.SaveChangesAsync(); });
            return id;
        }
        Task<BillingOperation> Read(Guid id) => Db(db => db.BillingOperations.AsNoTracking().SingleAsync(o => o.Id == id));
        Task<int> Count(Guid account) => Db(db => db.BillingOperations.CountAsync(o => o.AccountId == account));
        async Task<Exception?> Error(Func<Task> act) { try { await act(); return null; } catch (Exception e) { return e; } }
        BillingCommand Refund(long minor = 799) => new RefundPayment("ch_fictional", minor, "AUD", true);

        // Saved before it is sent, with nothing held open.
        var provider = new FakeBillingProvider(); var account = await Member(); var id = Guid.NewGuid();
        BillingOperation? seen = null; long open = -1;
        provider.Before = async () =>
        {
            seen = await Db(db => db.BillingOperations.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id));
            open = await Db(db => db.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND state LIKE 'idle in transaction%'").SingleAsync());
        };
        var done = await With(provider, o => o.RunAsync(id, account, Refund(), default));
        check("D565 the operation is saved as sent before the provider is called", seen is { State: BillingOperationState.Sent, Attempts: 1, Kind: RefundPayment.Name });
        check("D565 no transaction is open during the call", open == 0);
        check("D565 a clear answer completes it", done.State == BillingOperationState.Applied && await Read(id) is { State: BillingOperationState.Applied, ProviderReference: not null, CompletedAt: not null });
        provider.Before = null;
        var again = await With(provider, o => o.RunAsync(id, account, Refund(), default));
        check("D565 repeating a finished operation returns its result without a call", again.ProviderReference == done.ProviderReference && provider.Calls.Count == 1);
        check("D565 an operation id can't be reused for another request", await Error(() => With(provider, o => o.RunAsync(id, account, Refund(100), default))) is InvalidOperationException);
        check("D565 or for another account", await Error(async () => { var other = await Member(); await With(provider, o => o.RunAsync(id, other, Refund(), default)); }) is InvalidOperationException && provider.Calls.Count == 1);

        // The provider did it, but the answer was lost.
        provider = new FakeBillingProvider(); account = await Member(); id = Guid.NewGuid();
        provider.After = () => throw new HttpRequestException("fictional lost answer");
        check("D565 a lost answer leaves the result uncertain", (await With(provider, o => o.RunAsync(id, account, Refund(), default))).State == BillingOperationState.Uncertain && (await Read(id)).State == BillingOperationState.Uncertain);
        check("D565 nothing else starts while a result is uncertain", await Error(() => With(provider, o => o.RunAsync(Guid.NewGuid(), account, new EndSubscription("sub_1"), default))) is BillingBusyException busy && busy.Operation == id && await Count(account) == 1);
        provider.LookupUnavailable = true;
        check("D565 while the provider can't say, nothing is sent again", (await With(provider, o => o.RunAsync(id, account, Refund(), default))).State == BillingOperationState.Uncertain && provider.Calls.Count == 1 && provider.Lookups.Count == 1);
        provider.LookupUnavailable = false; provider.After = null;
        check("D565 once the provider confirms it, it completes without a second call", (await With(provider, o => o.RunAsync(id, account, Refund(), default))).State == BillingOperationState.Applied && provider.Calls.Count == 1 && provider.Applied.Count == 1);
        check("D565 then the account can go on", (await With(provider, o => o.RunAsync(Guid.NewGuid(), account, new EndSubscription("sub_1"), default))).State == BillingOperationState.Applied);

        // The request never arrived.
        provider = new FakeBillingProvider(); account = await Member(); id = Guid.NewGuid();
        provider.Before = () => throw new TimeoutException("fictional timeout");
        await With(provider, o => o.RunAsync(id, account, Refund(), default));
        provider.Before = null;
        check("D565 a request that never arrived is sent again with the same key", (await With(provider, o => o.RunAsync(id, account, Refund(), default))) is { State: BillingOperationState.Applied, Attempts: 2 }
            && provider.Calls.Count == 2 && provider.Calls.Distinct().Count() == 1 && provider.Lookups.Count == 1);

        // The process stopped mid-call: the row still says Sent.
        provider = new FakeBillingProvider(); account = await Member(); id = Guid.NewGuid();
        var crashed = new BillingOperation { Id = id, AccountId = account, Provider = provider.Provider, Environment = provider.Environment, Kind = RefundPayment.Name, Payload = Refund().Payload(), Fingerprint = Refund().Fingerprint(),
            State = BillingOperationState.Sent, Attempts = 1, CreatedAt = PgClock.UtcNow, UpdatedAt = PgClock.UtcNow };
        provider.Applied[crashed.Key] = "re_before_crash";
        await Db(async db => { db.Add(crashed); return await db.SaveChangesAsync(); });
        check("D565 after a crash the provider is asked first", await With(provider, o => o.ResumeAsync(id, default)) is { State: BillingOperationState.Applied, ProviderReference: "re_before_crash" } && provider.Calls.IsEmpty);
        check("D565 resuming something unknown does nothing", await With(provider, o => o.ResumeAsync(Guid.NewGuid(), default)) is null);

        // The caller went away during the call.
        provider = new FakeBillingProvider(); account = await Member(); id = Guid.NewGuid();
        using (var gone = new CancellationTokenSource())
        {
            provider.After = () => { gone.Cancel(); return Task.CompletedTask; };
            check("D565 a caller who leaves doesn't lose the operation", await Error(() => With(provider, o => o.RunAsync(id, account, Refund(), gone.Token))) is OperationCanceledException && (await Read(id)).State == BillingOperationState.Uncertain);
        }

        // A clear refusal.
        provider = new FakeBillingProvider(); account = await Member(); id = Guid.NewGuid();
        provider.Before = () => throw new BillingRefusedException("charge_already_refunded");
        check("D565 a clear refusal is final", await With(provider, o => o.RunAsync(id, account, Refund(), default)) is { State: BillingOperationState.Rejected, FailureCode: "charge_already_refunded" });
        provider.Before = null;
        check("D565 a refused operation is never sent again", (await With(provider, o => o.RunAsync(id, account, Refund(), default))).State == BillingOperationState.Rejected && provider.Calls.Count == 1);
        check("D565 a new operation may follow a refusal", (await With(provider, o => o.RunAsync(Guid.NewGuid(), account, Refund(), default))).State == BillingOperationState.Applied);

        // Refused before anything is saved.
        provider = new FakeBillingProvider { Capabilities = BillingCapabilities.Refunds }; account = await Member();
        check("D565 something the provider can't do is refused first", await Error(() => With(provider, o => o.RunAsync(Guid.NewGuid(), account, new EndSubscription("sub_1"), default))) is NotSupportedException && await Count(account) == 0 && provider.Calls.IsEmpty);
        check("D565 an open transaction is refused", await Error(() => Db(async db => { await using var transaction = await db.Database.BeginTransactionAsync(); return await new BillingOperations(db, provider, TimeProvider.System).RunAsync(Guid.NewGuid(), account, Refund(), default); })) is InvalidOperationException && provider.Calls.IsEmpty);
        check("D565 unsaved work is never swept in", await Error(() => Db(async db => { db.Add(new BillingCustomer { Id = Guid.NewGuid(), AccountId = account, ProviderCustomerId = "cus_unsaved" }); return await new BillingOperations(db, provider, TimeProvider.System).RunAsync(Guid.NewGuid(), account, Refund(), default); })) is InvalidOperationException && provider.Calls.IsEmpty);

        // Customers.
        provider = new FakeBillingProvider(); account = await Member();
        var customers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => With(provider, o => o.EnsureCustomerAsync(account, default))));
        check("D565 six simultaneous checkouts make one customer", customers.Select(c => c!.Id).Distinct().Count() == 1 && provider.Applied.Count == 1 && provider.Calls.Count == 1 && await Db(db => db.BillingCustomers.CountAsync(c => c.AccountId == account)) == 1);
        account = await Member(); provider.After = () => throw new HttpRequestException("fictional lost answer");
        check("D565 an uncertain customer isn't used", await With(provider, o => o.EnsureCustomerAsync(account, default)) is null);
        provider.After = null;
        check("D565 the next try finds the same customer", await With(provider, o => o.EnsureCustomerAsync(account, default)) is { } found && provider.Applied.Values.Contains(found.ProviderCustomerId) && provider.Applied.Count == 2 && await Count(account) == 1);
        var live = new FakeBillingProvider(BillingEnvironment.Live);
        check("D565 live has its own customer", await With(live, o => o.EnsureCustomerAsync(account, default)) is { Environment: BillingEnvironment.Live } && live.Applied.Count == 1);
        var calls = provider.Calls.Count;
        foreach (var (status, realm) in new[] { (AccountStatus.PendingDeletion, AccountRealm.Members), (AccountStatus.Deleted, AccountRealm.Members), (AccountStatus.Active, AccountRealm.Staff) })
        {
            var refused = await Member(status, realm);
            check($"D565 no customer for a {status} {realm} account", await Error(() => With(provider, o => o.EnsureCustomerAsync(refused, default))) is InvalidOperationException && provider.Calls.Count == calls);
        }
        check("D565 an operation belongs to its environment", await Error(() => With(live, o => o.ResumeAsync(crashed.Id, default))) is InvalidOperationException);
        check("D565 customers are only made the safe way", await Error(() => With(provider, o => o.RunAsync(Guid.NewGuid(), account, new CreateCustomer(account), default))) is ArgumentException);
        account = await Member(); id = Guid.NewGuid();
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => With(provider, o => o.RunAsync(id, account, Refund(), default))));
        check("D565 six copies of one refund send it once", provider.Calls.Count == calls + 1 && await Read(id) is { State: BillingOperationState.Applied, Attempts: 1 });

        // The database holds the line by itself.
        BillingOperation Row(BillingOperationState state, string? reference = null) => new() { Id = Guid.NewGuid(), AccountId = account, Kind = RefundPayment.Name, Payload = Refund().Payload(), Fingerprint = Refund().Fingerprint(), State = state, ProviderReference = reference, CreatedAt = PgClock.UtcNow, UpdatedAt = PgClock.UtcNow };
        Task<Exception?> Add(BillingOperation row) => Error(() => Db(async db => { db.Add(row); return await db.SaveChangesAsync(); }));
        check("D565 the database allows one unfinished operation per account", await Add(Row(BillingOperationState.Pending)) is null && await Add(Row(BillingOperationState.Uncertain)) is DbUpdateException);
        check("D565 the database refuses a finished operation without a result", await Add(Row(BillingOperationState.Applied)) is DbUpdateException && await Add(Row(BillingOperationState.Rejected)) is DbUpdateException);
        check("D565 rolling back is refused once operations exist", await Error(() => Db(async db => { await db.GetService<IMigrator>().MigrateAsync("20261227123746_BillingRecords"); return 0; })) is PostgresException && await Count(account) > 0);
    }
}
