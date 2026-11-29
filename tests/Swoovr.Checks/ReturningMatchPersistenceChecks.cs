using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Moderation;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D465 (#373): a returning-member match is never dropped. With no open case it opens one (as before); with an open case
/// it joins that case, raised to at least High in the admin queue, once per signal; nothing is blocked or lowered.
/// </summary>
static class ReturningMatchPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        await using var db = new SwoovrDbContext(options);
        var now = DateTimeOffset.UtcNow;
        Account Member() => new() { Id = Guid.NewGuid(), Issuer = "https://issuer.example.test/realms/members", Subject = "fictional-returning-" + Guid.NewGuid(),
            Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now };
        var (fresh, reported, urgent) = (Member(), Member(), Member());
        db.Accounts.AddRange(fresh, reported, urgent);
        var reportCase = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = reported.Id, Status = CaseStatus.Open, Queue = CaseQueue.Support,
            Priority = ReportPriority.Normal, CreatedAt = now, UpdatedAt = now };
        var urgentCase = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = urgent.Id, Status = CaseStatus.UnderReview, Queue = CaseQueue.Support,
            Priority = ReportPriority.Urgent, CreatedAt = now, UpdatedAt = now };
        db.ModerationCases.AddRange(reportCase, urgentCase);
        await db.SaveChangesAsync();

        await ReturningMatch.FlagAsync(db, fresh.Id, "identity", now, default); await db.SaveChangesAsync();
        var opened = await db.ModerationCases.AsNoTracking().SingleAsync(c => c.SubjectAccountId == fresh.Id);
        check("a match with no open case opens one, as before", opened.SystemFlag == "returning-terminated-identity" && opened.Queue == CaseQueue.Admin
            && opened.Priority == ReportPriority.High && opened.MatchSignals.SequenceEqual(["identity"]));

        await ReturningMatch.FlagAsync(db, reported.Id, "phone", now, default); await db.SaveChangesAsync();
        await ReturningMatch.FlagAsync(db, reported.Id, "phone", now, default); await db.SaveChangesAsync();
        var joined = await db.ModerationCases.AsNoTracking().Where(c => c.SubjectAccountId == reported.Id).ToListAsync();
        check("a match on an open case joins it instead of being dropped", joined.Count == 1 && joined[0].Id == reportCase.Id && joined[0].MatchSignals.SequenceEqual(["phone"])
            && joined[0].Priority == ReportPriority.High && joined[0].Queue == CaseQueue.Admin && joined[0].SystemFlag is null);
        check("the join is audited without the matched value",
            await db.AuditEntries.CountAsync(a => a.Action == "account.returning-terminated" && a.TargetId == reportCase.Id.ToString() && a.Detail == "phone:added") == 1);

        await ReturningMatch.FlagAsync(db, urgent.Id, "email", now, default); await db.SaveChangesAsync();
        var kept = await db.ModerationCases.AsNoTracking().SingleAsync(c => c.Id == urgentCase.Id);
        check("an urgent case stays urgent", kept.Priority == ReportPriority.Urgent && kept.MatchSignals.SequenceEqual(["email"]));
        check("nothing is blocked", await db.Accounts.AsNoTracking().CountAsync(a => (a.Id == fresh.Id || a.Id == reported.Id || a.Id == urgent.Id) && a.Status == AccountStatus.Active) == 3);
    }
}
