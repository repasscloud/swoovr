using Microsoft.EntityFrameworkCore;
using Npgsql;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Q207 (D522, #743) on real PostgreSQL: one open proposal per case (a decided one doesn't block the next), the proposed
/// request is kept as proposed, the case's reviewer is stored, a sign-off goes with its case, and the Trust and Safety
/// Leader flag defaults to off.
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
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync();
        }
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

        await db.ModerationCases.Where(c => c.Id == item.Id).ExecuteDeleteAsync();
        check("D522 a sign-off goes with its case (retention disposes them together)", !await db.CaseSignOffs.AnyAsync());
    }
}
