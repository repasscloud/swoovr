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

        // PR 650 review: a match never lands on a closed case, and a close never closes a match it hasn't seen.
        var (closedMember, racing) = (Member(), Member());
        db.Accounts.AddRange(closedMember, racing);
        var closedCase = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = closedMember.Id, Status = CaseStatus.Closed, ClosedAt = now, Queue = CaseQueue.Support,
            Priority = ReportPriority.Normal, CreatedAt = now, UpdatedAt = now };
        var racingCase = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = racing.Id, Status = CaseStatus.Open, Queue = CaseQueue.Support,
            Priority = ReportPriority.Normal, CreatedAt = now, UpdatedAt = now };
        db.ModerationCases.AddRange(closedCase, racingCase);
        await db.SaveChangesAsync();
        await ReturningMatch.FlagAsync(db, closedMember.Id, "identity", now, default); await db.SaveChangesAsync();
        var afterClose = await db.ModerationCases.AsNoTracking().Where(c => c.SubjectAccountId == closedMember.Id).ToListAsync();
        check("PR 650: a match after the case closed opens a new case; the closed one is untouched",
            afterClose.Count == 2 && afterClose.Single(c => c.Id == closedCase.Id).MatchSignals.Count == 0
            && afterClose.Single(c => c.Id != closedCase.Id) is { Status: CaseStatus.Open, Queue: CaseQueue.Admin } added && added.MatchSignals.SequenceEqual(["identity"]));

        await using (var webhook = new SwoovrDbContext(options))
        await using (var staff = new SwoovrDbContext(options))
        {
            await using var flagging = await webhook.Database.BeginTransactionAsync();
            await ReturningMatch.FlagAsync(webhook, racing.Id, "identity", now, default);
            await using var closing = await staff.Database.BeginTransactionAsync();
            var waiting = ReturningMatch.AddedSinceAsync(staff, racingCase.Id, [], default);
            var waited = await Task.WhenAny(waiting, Task.Delay(500)) != waiting;
            await webhook.SaveChangesAsync();
            await flagging.CommitAsync();
            var unseen = await waiting;
            check("PR 650: a close waits for a match being added, then sees it and refuses", waited && unseen.SequenceEqual(["identity"]));
            check("PR 650: a close that has seen the match may go ahead", (await ReturningMatch.AddedSinceAsync(staff, racingCase.Id, ["identity"], default)).Count == 0);
            await closing.RollbackAsync();
        }
        await using (var webhook = new SwoovrDbContext(options))
        await using (var staff = new SwoovrDbContext(options))
        {
            await using var closing = await staff.Database.BeginTransactionAsync();
            await ReturningMatch.AddedSinceAsync(staff, racingCase.Id, ["identity"], default);
            await staff.ModerationCases.Where(c => c.Id == racingCase.Id).ExecuteUpdateAsync(u => u.SetProperty(c => c.Status, CaseStatus.Closed).SetProperty(c => c.ClosedAt, now));
            await using var flagging = await webhook.Database.BeginTransactionAsync();
            var flag = ReturningMatch.FlagAsync(webhook, racing.Id, "phone", now, default);
            var waited = await Task.WhenAny(flag, Task.Delay(500)) != flag;
            await closing.CommitAsync();
            await flag;
            await webhook.SaveChangesAsync();
            await flagging.CommitAsync();
            var cases = await db.ModerationCases.AsNoTracking().Where(c => c.SubjectAccountId == racing.Id).ToListAsync();
            check("PR 650: a match racing a close that got there first opens a new case instead of joining the closed one", waited && cases.Count == 2
                && cases.Single(c => c.Id == racingCase.Id) is { Status: CaseStatus.Closed } closed && closed.MatchSignals.SequenceEqual(["identity"])
                && cases.Single(c => c.Id != racingCase.Id).MatchSignals.SequenceEqual(["phone"]));
        }
        // PR 650 review (second): a staff action (dismiss, warn, ...) marks the case Reviewed under the same row lock.
        var acted = Member();
        db.Accounts.Add(acted);
        var actedCase = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = acted.Id, Status = CaseStatus.UnderReview, Queue = CaseQueue.Support,
            Priority = ReportPriority.Normal, CreatedAt = now, UpdatedAt = now };
        db.ModerationCases.Add(actedCase);
        await db.SaveChangesAsync();
        await using (var webhook = new SwoovrDbContext(options))
        await using (var staff = new SwoovrDbContext(options))
        {
            await using var acting = await staff.Database.BeginTransactionAsync();
            await ReturningMatch.AddedSinceAsync(staff, actedCase.Id, [], default);
            await staff.ModerationCases.Where(c => c.Id == actedCase.Id).ExecuteUpdateAsync(u => u.SetProperty(c => c.Status, CaseStatus.Reviewed));
            await using var flagging = await webhook.Database.BeginTransactionAsync();
            var flag = ReturningMatch.FlagAsync(webhook, acted.Id, "email", now, default);
            var waited = await Task.WhenAny(flag, Task.Delay(500)) != flag;
            await acting.CommitAsync();
            await flag;
            await webhook.SaveChangesAsync();
            await flagging.CommitAsync();
            var cases = await db.ModerationCases.AsNoTracking().Where(c => c.SubjectAccountId == acted.Id).ToListAsync();
            check("PR 650: a match racing a staff action that marked the case Reviewed opens a new open case in the admin queue", waited && cases.Count == 2
                && cases.Single(c => c.Id == actedCase.Id) is { Status: CaseStatus.Reviewed } reviewed && reviewed.MatchSignals.Count == 0
                && cases.Single(c => c.Id != actedCase.Id) is { Status: CaseStatus.Open, Queue: CaseQueue.Admin } fresh2 && fresh2.MatchSignals.SequenceEqual(["email"]));
        }
        await using (var webhook = new SwoovrDbContext(options))
        await using (var staff = new SwoovrDbContext(options))
        {
            var second = Member();
            webhook.Accounts.Add(second);
            webhook.ModerationCases.Add(new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = second.Id, Status = CaseStatus.Open, Queue = CaseQueue.Support,
                Priority = ReportPriority.Normal, CreatedAt = now, UpdatedAt = now });
            await webhook.SaveChangesAsync();
            var secondCase = await webhook.ModerationCases.AsNoTracking().SingleAsync(c => c.SubjectAccountId == second.Id);
            await using var flagging = await webhook.Database.BeginTransactionAsync();
            await ReturningMatch.FlagAsync(webhook, second.Id, "identity", now, default);
            await using var acting = await staff.Database.BeginTransactionAsync();
            var waiting = ReturningMatch.AddedSinceAsync(staff, secondCase.Id, secondCase.MatchSignals, default);
            var waited = await Task.WhenAny(waiting, Task.Delay(500)) != waiting;
            await webhook.SaveChangesAsync();
            await flagging.CommitAsync();
            check("PR 650: a staff action loaded before the match waits for it, then sees it and refuses (the queue moved to Admin with it)",
                waited && (await waiting).SequenceEqual(["identity"])
                && await staff.ModerationCases.AsNoTracking().AnyAsync(c => c.Id == secondCase.Id && c.Queue == CaseQueue.Admin && c.Status == CaseStatus.Open));
            await acting.RollbackAsync();
        }
    }
}
