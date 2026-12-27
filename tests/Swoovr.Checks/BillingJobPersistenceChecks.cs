using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Swoovr.Api.Billing;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 790 (D566; B096–B100) on real PostgreSQL, fictional ids only, in a database of its own: only genuine events are kept,
/// once, with their job; a change and its follow-up are saved together or not at all; jobs are retried, handed over after a
/// crash, never run by two workers at once, and end in a list for a person; interrupted operations settle themselves.
/// </summary>
static class BillingJobPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_billjobs_" + Guid.NewGuid().ToString("N");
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
        var clock = new Clock { Now = new DateTimeOffset(2027, 2, 1, 9, 0, 0, TimeSpan.Zero) };
        async Task<T> Db<T>(Func<SwoovrDbContext, Task<T>> act) { await using var db = new SwoovrDbContext(options); return await act(db); }
        Task<int> Work(int limit, params IBillingJobHandler[] handlers) => Db(db => new BillingJobRunner(db, handlers, clock, NullLogger<BillingJobRunner>.Instance).RunDueAsync(limit, default));
        Task<BillingJob> Job(Guid subject) => Db(db => db.BillingJobs.AsNoTracking().SingleAsync(j => j.SubjectId == subject));
        async Task<Exception?> Error(Func<Task> act) { try { await act(); return null; } catch (Exception e) { return e; } }
        async Task<Guid> Queue(string kind, DateTimeOffset? due = null)
        {
            var subject = Guid.NewGuid();
            await Db(async db => { BillingJobRunner.Add(db, kind, subject, kind + ":" + subject, due ?? clock.Now, clock.Now); return await db.SaveChangesAsync(); });
            return subject;
        }

        // Inbox.
        var verifier = new SignedVerifier();
        Task<BillingEventOutcome> Accept(byte[] body, string? signature) => Db(db => new BillingInbox(db, verifier, clock).AcceptAsync(body, signature, default));
        byte[] Body(string id, string type = "customer.subscription.updated", string environment = "Test", string about = "sub_fictional") =>
            JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["id"] = id, ["type"] = type, ["environment"] = environment, ["object"] = about, ["note"] = "fictional private words" });
        var body = Body("evt_1");
        check("D566 an unsigned event is refused", await Accept(body, null) == BillingEventOutcome.Refused);
        check("D566 a wrong signature is refused", await Accept(body, SignedVerifier.Sign(Body("evt_2"))) == BillingEventOutcome.Refused);
        check("D566 a live event is refused by the test side", await Accept(Body("evt_live", environment: "Live"), SignedVerifier.Sign(Body("evt_live", environment: "Live"))) == BillingEventOutcome.Refused);
        check("D566 an event about nothing is refused", await Accept(Body("evt_empty", about: ""), SignedVerifier.Sign(Body("evt_empty", about: ""))) == BillingEventOutcome.Refused);
        check("D566 a refused event leaves nothing behind", await Db(db => db.BillingEvents.CountAsync()) == 0 && await Db(db => db.BillingJobs.CountAsync()) == 0);
        check("D566 a genuine event is accepted", await Accept(body, SignedVerifier.Sign(body)) == BillingEventOutcome.Accepted);
        var stored = await Db(db => db.BillingEvents.AsNoTracking().SingleAsync());
        check("D566 it is stored with its job, ids only", stored is { EventId: "evt_1", Type: "customer.subscription.updated", ObjectId: "sub_fictional" } && (await Job(stored.Id)).Kind == BillingInbox.JobKind
            && !JsonSerializer.Serialize(stored).Contains("private words"));
        check("D566 the same event again is a duplicate", await Accept(body, SignedVerifier.Sign(body)) == BillingEventOutcome.Duplicate);
        var raced = Body("evt_race"); var outcomes = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Accept(raced, SignedVerifier.Sign(raced))));
        check("D566 six simultaneous deliveries are accepted once", outcomes.Count(o => o == BillingEventOutcome.Accepted) == 1 && outcomes.Count(o => o == BillingEventOutcome.Duplicate) == 5
            && await Db(db => db.BillingEvents.CountAsync()) == 2 && await Db(db => db.BillingJobs.CountAsync()) == 2);
        var events = new Handler(BillingInbox.JobKind);
        check("D566 each accepted event is handled once", await Work(10, events) == 2 && events.Seen.Count == 2 && await Work(10, events) == 0);

        // A change and its follow-up.
        var lost = Guid.NewGuid();
        await Db(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.BillingCustomers.Add(new BillingCustomer { Id = lost, AccountId = lost, ProviderCustomerId = "cus_lost", CreatedAt = clock.Now });
            BillingJobRunner.Add(db, "note", lost, "note:lost", clock.Now, clock.Now);
            await db.SaveChangesAsync(); await transaction.RollbackAsync(); return 0;
        });
        check("D566 a change that is undone takes its follow-up with it", !await Db(db => db.BillingJobs.AnyAsync(j => j.SubjectId == lost)));
        var once = await Queue("note");
        check("D566 the same follow-up can't be queued twice", await Error(() => Db(async db => { BillingJobRunner.Add(db, "note", once, "note:" + once, clock.Now, clock.Now); return await db.SaveChangesAsync(); })) is DbUpdateException);

        // Retries.
        var notes = new Handler("note"); await Work(10, notes);
        var later = await Queue("note", clock.Now.AddHours(1));
        check("D566 a job waits for its time", await Work(10, notes) == 0);
        clock.Now = clock.Now.AddHours(1);
        check("D566 then it runs", await Work(10, notes) == 1 && await Job(later) is { CompletedAt: not null, LeaseId: null, Attempts: 1 });
        var broken = new Handler("broken") { Act = _ => throw new HttpRequestException("fictional secret detail") };
        var poison = await Queue("broken"); var after = await Queue("note");
        check("D566 a failing job doesn't hold up the next", await Work(10, broken, notes) == 2 && (await Job(after)).CompletedAt is not null);
        var failed = await Job(poison);
        check("D566 it waits before trying again, without the error's words", failed is { Attempts: 1, CompletedAt: null, FailedAt: null, LeaseId: null } && failed.DueAt == clock.Now + BillingJob.Wait(1) && failed.FailureCode == nameof(HttpRequestException) && await Work(10, broken) == 0);
        check("D566 waits grow and are capped", BillingJob.Wait(1) == TimeSpan.FromSeconds(30) && BillingJob.Wait(2) == TimeSpan.FromMinutes(1) && BillingJob.Wait(50) == TimeSpan.FromHours(6));
        for (var i = 0; i < 20; i++) { clock.Now = clock.Now.AddHours(7); await Work(10, broken); }
        check("D566 after ten attempts it waits for a person", await Job(poison) is { Attempts: BillingJob.MaximumAttempts, FailedAt: not null, CompletedAt: null } && broken.Seen.Count == BillingJob.MaximumAttempts);
        Task<IReadOnlyList<BillingJob>> Failed() => Db(db => new BillingJobRunner(db, [], clock, NullLogger<BillingJobRunner>.Instance).FailedAsync(50, default));
        Task<bool> Retry(Guid id) => Db(db => new BillingJobRunner(db, [], clock, NullLogger<BillingJobRunner>.Instance).RetryAsync(id, default));
        check("D566 it is on the failed list", (await Failed()).Select(j => j.SubjectId).SequenceEqual([poison]));
        broken.Act = _ => Task.CompletedTask;
        check("D566 a person can send it round again", await Retry(failed.Id) && await Work(10, broken) == 1 && (await Job(poison)).CompletedAt is not null && (await Failed()).Count == 0);
        check("D566 a finished job can't be sent round again", !await Retry(failed.Id));
        var orphan = await Queue("nobody");
        check("D566 a job nobody handles is kept, not lost", await Work(10, notes) == 1 && await Job(orphan) is { FailureCode: "no-handler", CompletedAt: null });

        // Several workers, and crashes.
        for (var i = 0; i < 12; i++) await Queue("shared");
        var shared = new Handler("shared") { Act = _ => Task.Delay(20) };
        var counts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Work(12, shared)));
        check("D566 four workers share twelve jobs without repeating one", counts.Sum() == 12 && shared.Seen.Count == 12 && shared.Seen.Distinct().Count() == 12);
        var held = await Queue("held"); long open = -1; var nested = -1;
        var holder = new Handler("held");
        holder.Act = async _ =>
        {
            open = await Db(db => db.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND state LIKE 'idle in transaction%'").SingleAsync());
            nested = await Work(10, new Handler("held"));
        };
        await Work(1, holder);
        check("D566 no transaction is open while a job runs", open == 0);
        check("D566 a job being worked on isn't taken by another worker", nested == 0 && (await Job(held)).CompletedAt is not null);
        async Task Crash(Guid subject, int attempts) => await Db(db => db.BillingJobs.Where(j => j.SubjectId == subject).ExecuteUpdateAsync(u => u.SetProperty(j => j.LeaseId, Guid.NewGuid()).SetProperty(j => j.LeasedUntil, clock.Now + BillingJob.Lease).SetProperty(j => j.Attempts, attempts)));
        var stopped = await Queue("note"); await Crash(stopped, 1);
        check("D566 a stopped worker's job waits for its lease", await Work(10, notes) == 0);
        clock.Now += BillingJob.Lease;
        check("D566 then another worker finishes it", await Work(10, notes) >= 1 && await Job(stopped) is { CompletedAt: not null, Attempts: 2 });
        var killer = await Queue("note"); await Crash(killer, BillingJob.MaximumAttempts); clock.Now += BillingJob.Lease; var before = notes.Seen.Count;
        await Work(10, notes);
        check("D566 a job that stops its worker every time ends on the list too", await Job(killer) is { FailedAt: not null, FailureCode: "worker-stopped" } && notes.Seen.Count == before);
        var slow = await Queue("slow"); var thief = Guid.NewGuid();
        await Work(1, new Handler("slow") { Act = _ => Db(db => db.BillingJobs.Where(j => j.SubjectId == slow).ExecuteUpdateAsync(u => u.SetProperty(j => j.LeaseId, thief))) });
        check("D566 a worker that lost its lease changes nothing", await Job(slow) is { CompletedAt: null } taken && taken.LeaseId == thief);

        // Interrupted operations settle themselves.
        var provider = new FakeBillingProvider { After = () => throw new HttpRequestException("fictional lost answer") };
        Task<T> With<T>(Func<BillingOperations, Task<T>> act) => Db(db => act(new BillingOperations(db, provider, clock)));
        Task<int> Settle() => Db(db => new BillingJobRunner(db, [new SettleOperationHandler(new BillingOperations(db, provider, clock))], clock, NullLogger<BillingJobRunner>.Instance).RunDueAsync(10, default));
        Task<BillingOperation> Operation(Guid id) => Db(db => db.BillingOperations.AsNoTracking().SingleAsync(o => o.Id == id));
        var operation = Guid.NewGuid();
        await With(o => o.RunAsync(operation, Guid.NewGuid(), new EndSubscription("sub_1"), default));
        check("D566 an operation is saved with its settling job", await Job(operation) is { Kind: SettleOperationHandler.Name } settling && settling.DueAt == clock.Now + SettleOperationHandler.Delay && (await Operation(operation)).State == BillingOperationState.Uncertain);
        clock.Now += SettleOperationHandler.Delay; provider.LookupUnavailable = true;
        await Settle();
        check("D566 while the provider can't say, it stays unsettled and is tried again", (await Operation(operation)).State == BillingOperationState.Uncertain && await Job(operation) is { CompletedAt: null, FailureCode: "operation-unsettled" });
        provider.LookupUnavailable = false; clock.Now = clock.Now.AddHours(1);
        await Settle();
        check("D566 a lost answer settles itself, without a second call", (await Operation(operation)).State == BillingOperationState.Applied && provider.Calls.Count == 1 && (await Job(operation)).CompletedAt is not null);
        provider.After = null; operation = Guid.NewGuid();
        await With(o => o.RunAsync(operation, Guid.NewGuid(), new EndSubscription("sub_2"), default));
        clock.Now = clock.Now.AddHours(1); await Settle();
        check("D566 a finished operation's job has nothing to do", provider.Calls.Count == 2 && (await Job(operation)).CompletedAt is not null);

        check("D566 rolling back is refused once events or jobs exist", await Error(() => Db(async db => { await db.GetService<IMigrator>().MigrateAsync("20261227145541_BillingOperations"); return 0; })) is PostgresException);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Handler(string kind) : IBillingJobHandler
    {
        public string Kind => kind;
        public System.Collections.Concurrent.ConcurrentQueue<Guid> Seen { get; } = new();
        public Func<BillingJob, Task> Act { get; set; } = _ => Task.CompletedTask;
        public async Task HandleAsync(BillingJob job, CancellationToken cancellationToken) { Seen.Enqueue(job.SubjectId); await Act(job); }
    }

    /// <summary>A stand-in for a provider's signed messages: HMAC-SHA256 over the exact bytes, with a made-up secret.</summary>
    private sealed class SignedVerifier : IBillingEventVerifier
    {
        private static readonly byte[] Secret = Encoding.UTF8.GetBytes("fictional-test-only");
        public BillingProvider Provider => BillingProvider.Stripe;
        public BillingEnvironment Environment => BillingEnvironment.Test;
        public IReadOnlySet<string> Handled { get; } = new HashSet<string> { "invoice.paid", "customer.subscription.updated", "customer.subscription.deleted" };
        public static string Sign(byte[] body) => Convert.ToHexString(HMACSHA256.HashData(Secret, body));
        public VerifiedBillingEvent? Verify(ReadOnlyMemory<byte> body, string? signature, DateTimeOffset now)
        {
            if (signature is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(signature), Encoding.ASCII.GetBytes(Sign(body.ToArray())))) return null;
            var fields = JsonSerializer.Deserialize<Dictionary<string, string>>(body.Span)!;
            return new(Enum.Parse<BillingEnvironment>(fields["environment"]), fields["id"], fields["type"], fields["object"], now);
        }
    }
}
