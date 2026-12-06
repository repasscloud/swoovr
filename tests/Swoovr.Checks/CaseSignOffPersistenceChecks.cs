using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Swoovr.Api.Accounts;
using Swoovr.Api.Evidence;
using Swoovr.Api.Moderation;
using Swoovr.Api.Retention;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Q207 (D522, #743) on real PostgreSQL: one open proposal per case (a decided one doesn't block the next), the proposed
/// request is kept as proposed, the case's reviewer is stored, a sign-off goes with its case, and the Trust and Safety
/// Leader flag defaults to off. PR 858 review: a pending proposal keeps the case content, and when the content expires a
/// proposal keeps its decision metadata but not its reason or internal note.
/// </summary>
static class CaseSignOffPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_case_sign_off_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(original) { Database = name, Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(connection).Options;
            await using (var migrate = new SwoovrDbContext(options)) await migrate.Database.MigrateAsync();
            await using var db = new SwoovrDbContext(options);
            await RunAsync(db, check);
            await LeaderAppointmentsAsync(options, check);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync();
        }
    }

    /// <summary>PR 923 review: grants to two different accounts, with one leader already holding it, must not both pass the
    /// two-leader count. The shared leader lease (API and CLI) serialises them across connections.</summary>
    private static async Task LeaderAppointmentsAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        await using (var setup = new SwoovrDbContext(options))
        {
            await setup.Accounts.ExecuteUpdateAsync(u => u.SetProperty(a => a.TrustSafetyLeader, false));
            var existing = await setup.Accounts.Where(a => a.Realm == AccountRealm.Staff).Select(a => a.Id).FirstAsync();
            await setup.Accounts.Where(a => a.Id == existing).ExecuteUpdateAsync(u => u.SetProperty(a => a.TrustSafetyLeader, true));
        }
        Guid[] candidates = [Guid.NewGuid(), Guid.NewGuid()];
        await using (var setup = new SwoovrDbContext(options))
        {
            foreach (var id in candidates)
                setup.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/staff", Subject = "leader-race-" + id, Realm = AccountRealm.Staff, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            await setup.SaveChangesAsync();
        }

        await using (var first = new SwoovrDbContext(options))
        await using (var second = new SwoovrDbContext(options))
        {
            var held = await AccountLifecycleLease.AcquireLeaderAppointmentsAsync(first, CancellationToken.None);
            var waiting = AccountLifecycleLease.AcquireLeaderAppointmentsAsync(second, CancellationToken.None);
            var blocked = await Task.WhenAny(waiting, Task.Delay(500)) != waiting;
            await held.DisposeAsync();
            var acquired = await Task.WhenAny(waiting, Task.Delay(5000)) == waiting;
            if (acquired) await (await waiting).DisposeAsync();
            check("PR 923 review: a second leader appointment waits while another holds the leader lease", blocked);
            check("PR 923 review: the leader lease is released for the next appointment", acquired);
        }

        // The endpoint's critical section (lease → count → grant → save), raced from two connections with a pause between the
        // count and the save: only one of the two candidates may become the second leader.
        async Task<bool> AppointAsync(Guid id)
        {
            await using var db = new SwoovrDbContext(options);
            await using var lease = await AccountLifecycleLease.AcquireLeaderAppointmentsAsync(db, CancellationToken.None);
            var others = await db.Accounts.CountAsync(a => a.TrustSafetyLeader && a.Id != id);
            if (!CaseSignOffPolicy.CanAppointLeader(others)) return false;
            await Task.Delay(300);
            var target = await db.Accounts.SingleAsync(a => a.Id == id);
            target.TrustSafetyLeader = true;
            await db.SaveChangesAsync();
            return true;
        }
        var results = await Task.WhenAll(candidates.Select(AppointAsync));
        await using (var verify = new SwoovrDbContext(options))
            check("PR 923 review: concurrent appointments to two accounts leave at most two leaders",
                results.Count(r => r) == 1 && await verify.Accounts.CountAsync(a => a.TrustSafetyLeader) == CaseSignOffPolicy.MaxLeaders);
    }

    private static async Task RunAsync(SwoovrDbContext db, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        Guid subject = Guid.NewGuid(), proposer = Guid.NewGuid(), leader = Guid.NewGuid();
        db.Accounts.Add(new Account { Id = subject, Issuer = "https://issuer.example.test/realms/members", Subject = "sign-off-" + subject, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        db.MemberProfiles.Add(new MemberProfile { AccountId = subject, PublicId = Guid.NewGuid(), DisplayName = "Fictional staff member", AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1), Employee = true });
        foreach (var id in new[] { proposer, leader })
            db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/staff", Subject = "sign-off-staff-" + id, Realm = AccountRealm.Staff, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        var item = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = subject, Status = CaseStatus.UnderReview, Queue = CaseQueue.Admin, Priority = ReportPriority.Normal, CreatedAt = now, UpdatedAt = now, AssignedTo = proposer, AssignedAt = now };
        db.ModerationCases.Add(item);
        await db.SaveChangesAsync();

        check("D522 the Trust and Safety Leader flag is off unless granted", !await db.Accounts.AnyAsync(a => a.TrustSafetyLeader));
        await db.Accounts.Where(a => a.Id == leader).ExecuteUpdateAsync(u => u.SetProperty(a => a.TrustSafetyLeader, true));
        check("D522 the leader flag is stored", await db.Accounts.Where(a => a.TrustSafetyLeader).Select(a => a.Id).SingleAsync() == leader);
        // Q218.1 A: with the leader and a deputy holding it, a third can't be appointed (the count StaffAccountEndpoints and the CLI read).
        check("Q218.1 A one deputy may still be appointed", CaseSignOffPolicy.CanAppointLeader(await db.Accounts.CountAsync(a => a.TrustSafetyLeader && a.Id != proposer)));
        await db.Accounts.Where(a => a.Id == proposer).ExecuteUpdateAsync(u => u.SetProperty(a => a.TrustSafetyLeader, true));
        check("Q218.1 A no third leader", !CaseSignOffPolicy.CanAppointLeader(await db.Accounts.CountAsync(a => a.TrustSafetyLeader && a.Id != subject))
            && CaseSignOffPolicy.CanAppointLeader(await db.Accounts.CountAsync(a => a.TrustSafetyLeader && a.Id != proposer)));
        await db.Accounts.Where(a => a.Id == proposer).ExecuteUpdateAsync(u => u.SetProperty(a => a.TrustSafetyLeader, false));
        db.ChangeTracker.Clear();
        check("D522 the case's reviewer is stored", (await db.ModerationCases.AsNoTracking().SingleAsync(c => c.Id == item.Id)).AssignedTo == proposer);

        CaseSignOff Proposal() => new()
        {
            Id = Guid.NewGuid(), CaseId = item.Id, SubjectAccountId = subject, Action = "warn", Request = "{\"action\":\"warn\",\"reason\":\"Fictional reason\"}",
            ProposedBy = proposer, ProposedAt = now, State = CaseSignOffState.Proposed,
        };
        var first = Proposal();
        db.CaseSignOffs.Add(first);
        await db.SaveChangesAsync();
        db.CaseSignOffs.Add(Proposal());
        var refused = false;
        try { await db.SaveChangesAsync(); } catch (DbUpdateException) { refused = true; }
        db.ChangeTracker.Clear();
        check("D522 the database refuses a second open proposal on one case", refused);
        var stored = await db.CaseSignOffs.AsNoTracking().SingleAsync(o => o.Id == first.Id);
        check("D522 the proposal keeps the request as proposed", stored.Request.Contains("Fictional reason") && stored.State == CaseSignOffState.Proposed && stored.AdminApprovedBy is null && stored.LeaderApprovedBy is null);
        check("D522 the state is stored as its name", await db.Database.SqlQueryRaw<string>("SELECT state AS \"Value\" FROM case_sign_offs").SingleAsync() == "Proposed");

        await db.CaseSignOffs.Where(o => o.Id == first.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.State, CaseSignOffState.Rejected).SetProperty(o => o.DecidedAt, now));
        db.CaseSignOffs.Add(Proposal());
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        check("D522 a rejected proposal doesn't block the next one", await db.CaseSignOffs.CountAsync(o => o.CaseId == item.Id) == 2);

        // PR 858 review: the leader's no-other-admin exception uses the whole case's conflict scope, as the approval does.
        Guid other = Guid.NewGuid(), reporter = Guid.NewGuid();
        db.Accounts.Add(new Account { Id = other, Issuer = "https://issuer.example.test/realms/staff", Subject = "sign-off-staff-" + other, Realm = AccountRealm.Staff, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        db.Accounts.Add(new Account { Id = reporter, Issuer = "https://issuer.example.test/realms/members", Subject = "sign-off-reporter-" + reporter, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        db.RoleGrants.Add(new RoleGrant { Id = Guid.NewGuid(), AccountId = other, Role = AccountRole.Admin, GrantedAt = now });
        db.Reports.Add(new Report { Id = Guid.NewGuid(), ReporterAccountId = reporter, SubjectAccountId = subject, SubjectType = ReportSubject.Profile, SubjectRef = subject.ToString(),
            CategoryId = await db.ReportCategories.Select(c => c.Id).FirstAsync(), Priority = ReportPriority.Normal, CaseId = item.Id, CreatedAt = now });
        await db.SaveChangesAsync();
        check("PR 858 review: another active admin with no conflict means the leader can't approve alone",
            !await ModerationEndpoints.NoOtherAdminAsync(db, proposer, leader, item.Id, subject, CancellationToken.None));
        db.StaffExclusions.Add(new StaffExclusion { StaffAccountId = other, SubjectAccountId = reporter, Reason = "Fictional conflict", CreatedBy = leader, CreatedAt = now });
        await db.SaveChangesAsync();
        check("PR 858 review: an admin conflicted with the case's reporter doesn't count as another admin",
            await ModerationEndpoints.NoOtherAdminAsync(db, proposer, leader, item.Id, subject, CancellationToken.None));
        // PR 858 review: a root admin holds Admin without a role grant, so counts as another admin.
        var root = Guid.NewGuid();
        db.Accounts.Add(new Account { Id = root, Issuer = "https://issuer.example.test/realms/staff", Subject = "sign-off-root-" + root, Realm = AccountRealm.Staff, Status = AccountStatus.Active, IsRootAdmin = true, CreatedAt = now, LastSeenAt = now });
        await db.SaveChangesAsync();
        check("PR 858 review: a root admin without an Admin grant counts as another admin",
            !await ModerationEndpoints.NoOtherAdminAsync(db, proposer, leader, item.Id, subject, CancellationToken.None));
        db.StaffExclusions.Add(new StaffExclusion { StaffAccountId = root, SubjectAccountId = subject, Reason = "Fictional conflict", CreatedBy = leader, CreatedAt = now });
        await db.SaveChangesAsync();
        check("PR 858 review: a conflicted root admin doesn't count",
            await ModerationEndpoints.NoOtherAdminAsync(db, proposer, leader, item.Id, subject, CancellationToken.None));
        db.ChangeTracker.Clear();

        await RetentionAsync(db, subject, proposer, now, check);

        await db.ModerationCases.Where(c => c.Id == item.Id).ExecuteDeleteAsync();
        check("D522 a sign-off goes with its case (retention disposes them together)", !await db.CaseSignOffs.AnyAsync(o => o.CaseId == item.Id));
    }

    /// <summary>PR 858 review: what a proposal keeps once the case content has expired, and that a pending one keeps the content.</summary>
    private static async Task RetentionAsync(SwoovrDbContext db, Guid subject, Guid proposer, DateTimeOffset now, Action<string, bool> check)
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var full = new ModerationActionRequest("restrict", "Fictional proposed reason", 7, HideFromDiscovery: true, NoNewRequests: false, NoMessages: true,
            Reporting: new ModerationReportingChoice("harassment", "staff-review"), ReasonCode: "fictional-code", Note: "Fictional internal note", NoPhotoUploads: true);
        var redacted = JsonSerializer.Deserialize<ModerationActionRequest>(ModerationEndpoints.RedactedSignOffRequest(JsonSerializer.Serialize(full, json)), json)!;
        check("PR 858 review: an expired proposal keeps its action, days, scopes, reporting choice and reason code",
            redacted is { Action: "restrict", Days: 7, HideFromDiscovery: true, NoNewRequests: false, NoMessages: true, NoPhotoUploads: true, ReasonCode: "fictional-code" }
            && redacted.Reporting == full.Reporting);
        check("PR 858 review: an expired proposal loses its reason and internal note",
            redacted.Note is null && redacted.Reason == "Historical enforcement decision; detailed record retention ended.");

        // PR 858 review: the largest valid request (1000-character reason and note, every character JSON-escaped) is stored.
        var escaped = JsonSerializer.Serialize(full with { Reason = new string('\u4E2D', 1000), Note = new string('\u6587', 1000) }, json);
        var large = new CaseSignOff { Id = Guid.NewGuid(), CaseId = (await db.ModerationCases.Select(c => c.Id).FirstAsync()), SubjectAccountId = subject, Action = "restrict",
            Request = escaped, ProposedBy = proposer, ProposedAt = now, State = CaseSignOffState.Rejected, DecidedAt = now };
        db.CaseSignOffs.Add(large);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        check("PR 858 review: a proposal over 8192 characters once JSON-escaped is stored whole",
            escaped.Length > 12000 && (await db.CaseSignOffs.AsNoTracking().SingleAsync(o => o.Id == large.Id)).Request == escaped);

        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        using var services = new ServiceCollection().AddSingleton(db).AddSingleton<IConfiguration>(config).AddSingleton<IHostEnvironment>(new Development())
            .AddSingleton(TimeProvider.System).AddLogging().BuildServiceProvider();
        var founders = new Founders(services, config, new Sink(), NullLogger<Founders>.Instance);
        var retention = new SafetyRetention(db, new EvidencePreservation(services, new EvidenceKeys(config, founders), new ContactHistoryKeys(config, founders)));
        // Closed 18 months ago: its content (kept 12 months after closing) is due.
        var closed = now.AddMonths(-18);
        var old = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = subject, Status = CaseStatus.Closed, Queue = CaseQueue.Admin, Priority = ReportPriority.Normal,
            CreatedAt = closed, UpdatedAt = closed, ClosedAt = closed };
        var proposal = new CaseSignOff { Id = Guid.NewGuid(), CaseId = old.Id, SubjectAccountId = subject, Action = "restrict", Request = JsonSerializer.Serialize(full, json),
            ProposedBy = proposer, ProposedAt = closed, State = CaseSignOffState.Proposed };
        db.ModerationCases.Add(old);
        db.CaseSignOffs.Add(proposal);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await retention.PurgeAsync(now, CancellationToken.None, onlyCase: old.Id);
        check("PR 858 review: a proposal waiting for sign-off keeps the case content",
            await db.ModerationCases.AnyAsync(c => c.Id == old.Id && c.EvidencePurgedAt == null)
            && (await db.CaseSignOffs.AsNoTracking().SingleAsync(o => o.Id == proposal.Id)).Request.Contains("Fictional internal note"));

        await db.CaseSignOffs.Where(o => o.Id == proposal.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.State, CaseSignOffState.Approved).SetProperty(o => o.DecidedAt, closed));
        db.ChangeTracker.Clear();
        await retention.PurgeAsync(now, CancellationToken.None, onlyCase: old.Id);
        var kept = await db.CaseSignOffs.AsNoTracking().SingleAsync(o => o.Id == proposal.Id);
        check("PR 858 review: case-content expiry redacts the proposal's reason and internal note in the same run",
            await db.ModerationCases.AnyAsync(c => c.Id == old.Id && c.EvidencePurgedAt != null)
            && !kept.Request.Contains("Fictional internal note") && !kept.Request.Contains("Fictional proposed reason")
            && kept.Request.Contains("restrict") && kept.State == CaseSignOffState.Approved && kept.ProposedBy == proposer);
    }

    private sealed class Development : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Swoovr.Checks";
        public string ContentRootPath { get; set; } = "/";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class Sink : IEmailSender { public Task<bool> SendAsync(EmailMessage message, CancellationToken token) => Task.FromResult(false); }
}
