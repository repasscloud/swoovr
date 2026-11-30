using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Moderation;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 721 (D489, DEFAULT): staff find a report by the SW- reference a member reads out, in the case queue (any status)
/// and the ticket list (requests linked to that report's case), with the support lookup's rule that support never sees an
/// admin-queue case. Fictional fixtures only.
/// </summary>
static class SupportReferenceSearchPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        await using var db = new SwoovrDbContext(options);
        await db.Database.MigrateAsync();
        var now = DateTimeOffset.UtcNow;
        Account Member() => new() { Id = Guid.NewGuid(), Issuer = "https://issuer.example.test/realms/members", Subject = "fictional-reference-" + Guid.NewGuid(),
            Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now };
        var (reporter, subject, serious) = (Member(), Member(), Member());
        db.Accounts.AddRange(reporter, subject, serious);
        var category = await db.ReportCategories.OrderBy(c => c.SortOrder).Select(c => c.Id).FirstAsync();
        var closed = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = subject.Id, Status = CaseStatus.Closed, ClosedAt = now, Queue = CaseQueue.Support,
            Priority = ReportPriority.Normal, CreatedAt = now, UpdatedAt = now };
        var restricted = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = serious.Id, Status = CaseStatus.Open, Queue = CaseQueue.Admin,
            Priority = ReportPriority.Urgent, CreatedAt = now, UpdatedAt = now };
        db.ModerationCases.AddRange(closed, restricted);
        string reference;
        do reference = SupportReference.New(); while (await db.Reports.AnyAsync(r => r.SupportReference == reference));
        string adminReference;
        do adminReference = SupportReference.New(); while (adminReference == reference || await db.Reports.AnyAsync(r => r.SupportReference == adminReference));
        Report Report(ModerationCase item, string sw) => new() { Id = Guid.NewGuid(), CaseId = item.Id, ReporterAccountId = reporter.Id, SubjectAccountId = item.SubjectAccountId,
            SubjectType = ReportSubject.Profile, SubjectRef = item.SubjectAccountId.ToString(), CategoryId = category, CreatedAt = now, SupportReference = sw };
        db.Reports.AddRange(Report(closed, reference), Report(restricted, adminReference));
        db.Add(new TicketingCaseLink { Id = Guid.NewGuid(), ProviderTicketId = 72106, CaseId = closed.Id, LinkedBy = reporter.Id, LinkedAt = now });
        db.Add(new TicketingCaseLink { Id = Guid.NewGuid(), ProviderTicketId = 72101, CaseId = closed.Id, LinkedBy = reporter.Id, LinkedAt = now });
        db.Add(new TicketingCaseLink { Id = Guid.NewGuid(), ProviderTicketId = 72107, CaseId = restricted.Id, LinkedBy = reporter.Id, LinkedAt = now });
        await db.SaveChangesAsync();
        try
        {
            var typed = "  " + reference.ToLowerInvariant().Replace("-", " ") + " ";
            check("#721: a closed case is found by its report's reference", (await SupportReferenceSearch.CasesAsync(db, reference, false, default))?.SequenceEqual([closed.Id]) == true);
            check("#721: a lowercase reference with spaces is normalised", (await SupportReferenceSearch.CasesAsync(db, typed, false, default))?.SequenceEqual([closed.Id]) == true);
            check("#721: support never finds an admin-queue case by reference; admin does",
                (await SupportReferenceSearch.CasesAsync(db, adminReference, false, default))?.Length == 0
                && (await SupportReferenceSearch.CasesAsync(db, adminReference, true, default))?.SequenceEqual([restricted.Id]) == true);
            var unknown = SupportReference.New();
            while (unknown == reference || unknown == adminReference || await db.Reports.AnyAsync(r => r.SupportReference == unknown)) unknown = SupportReference.New();
            check("#721: an unknown or mistyped reference finds nothing, never the whole queue; a blank one isn't asked",
                (await SupportReferenceSearch.CasesAsync(db, unknown, true, default))?.Length == 0
                && (await SupportReferenceSearch.CasesAsync(db, "SW-ABC2O4", true, default))?.Length == 0
                && (await SupportReferenceSearch.CasesAsync(db, "Fictional name", true, default))?.Length == 0
                && await SupportReferenceSearch.CasesAsync(db, "  ", true, default) is null && await SupportReferenceSearch.CasesAsync(db, null, true, default) is null
                && (await SupportReferenceSearch.TicketsAsync(db, unknown, true, default))?.Length == 0);
            check("#721: the ticket list resolves a reference to the case's linked requests",
                (await SupportReferenceSearch.TicketsAsync(db, typed, false, default))?.SequenceEqual([72101L, 72106L]) == true);
            check("#721: a ticket search needs the SW prefix and keeps the admin-queue rule",
                await SupportReferenceSearch.TicketsAsync(db, reference[3..], true, default) is null
                && (await SupportReferenceSearch.TicketsAsync(db, adminReference, false, default))?.Length == 0
                && (await SupportReferenceSearch.TicketsAsync(db, adminReference, true, default))?.SequenceEqual([72107L]) == true);
        }
        finally
        {
            Guid[] cases = [closed.Id, restricted.Id];
            await db.Set<TicketingCaseLink>().Where(l => cases.Contains(l.CaseId)).ExecuteDeleteAsync();
            await db.Reports.Where(r => cases.Contains(r.CaseId)).ExecuteDeleteAsync();
            await db.ModerationCases.Where(c => cases.Contains(c.Id)).ExecuteDeleteAsync();
            Guid[] people = [reporter.Id, subject.Id, serious.Id];
            await db.Accounts.Where(a => people.Contains(a.Id)).ExecuteDeleteAsync();
        }
    }
}
