using Microsoft.EntityFrameworkCore;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Moderation;

/// <summary>
/// D489 (DEFAULT, #721): staff find a report by the SW- reference a member reads out, from the case queue and the ticket
/// list as well as the support lookup. The same rules as the lookup: any case status, and support never sees an
/// admin-queue case (D134). Callers still apply their own conflict-of-interest and ticket access checks.
/// </summary>
public static class SupportReferenceSearch
{
    /// <summary>
    /// The case(s) holding the report with this reference: null when none was asked for (blank); empty when the text isn't
    /// a valid reference (a typo finds nothing, never the whole queue) or no report visible to this role has it.
    /// </summary>
    public static async Task<Guid[]?> CasesAsync(SwoovrDbContext db, string? reference, bool admin, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        if (SupportReference.Normalise(reference) is not { } normal) return [];
        return await (from r in db.Reports
                      join c in db.ModerationCases on r.CaseId equals c.Id
                      where r.SupportReference == normal && (admin || c.Queue == CaseQueue.Support)
                      select c.Id).Distinct().ToArrayAsync(cancellationToken);
    }

    /// <summary>
    /// The helpdesk tickets linked to the case of the report with this reference, oldest first; null when the text isn't a
    /// reference typed as one (it must start with "SW", see <see cref="SupportReference.Search"/>).
    /// </summary>
    public static async Task<long[]?> TicketsAsync(SwoovrDbContext db, string? text, bool admin, CancellationToken cancellationToken)
    {
        if (SupportReference.Search(text) is not { } normal) return null;
        var cases = await CasesAsync(db, normal, admin, cancellationToken) ?? [];        if (cases.Length == 0) return [];
        return await db.Set<TicketingCaseLink>().Where(l => cases.Contains(l.CaseId)).Select(l => l.ProviderTicketId).Distinct()
            .OrderBy(id => id).ToArrayAsync(cancellationToken);
    }
}
