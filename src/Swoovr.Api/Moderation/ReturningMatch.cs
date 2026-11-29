using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Moderation;

/// <summary>
/// D465 (#373, D191/D171/#87, F6 CONFIRMED 29 November 2026): a member whose verified identity, mobile or email matches a
/// terminated member's is flagged for manual staff review. A match is a lead, never proof, and nothing is blocked.
/// There is one open case per member, so a match on a member who already has one is added to it (raised to High, in the
/// admin queue) rather than dropped. A new case is left for the caller to save.
/// </summary>
public static class ReturningMatch
{
    public static readonly IReadOnlyDictionary<string, string> Flags = new Dictionary<string, string>
    {
        ["identity"] = "returning-terminated-identity", ["phone"] = "returning-terminated-phone", ["email"] = "returning-terminated",
    };

    /// <summary>
    /// PR 650 review: joining an open case is one conditional update, run now in the caller's connection (and transaction,
    /// when there is one), that applies only while the case is still open. A staff close or action (which marks it Reviewed)
    /// that got there first makes it match nothing, so the signal opens a new case instead of landing on one that left the
    /// queue; a close or action that comes after waits for the row and refuses while a signal it hasn't seen is there
    /// (<see cref="AddedSinceAsync"/>).
    /// </summary>
    public static async Task FlagAsync(SwoovrDbContext db, Guid account, string signal, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!Flags.TryGetValue(signal, out var flag)) throw new ArgumentOutOfRangeException(nameof(signal));
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var open = await db.ModerationCases.AsNoTracking().Where(c => c.SubjectAccountId == account && (c.Status == CaseStatus.Open || c.Status == CaseStatus.UnderReview))
                .Select(c => new { c.Id, c.MatchSignals }).SingleOrDefaultAsync(cancellationToken);
            if (open is null) break;
            if (open.MatchSignals.Contains(signal)) return;
            // Already open for something else: the match joins it, at High or above in the admin queue, where returning matches are decided.
            var joined = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE moderation_cases SET match_signals = array_append(match_signals, {signal}),
                    priority = CASE WHEN priority = {nameof(ReportPriority.Urgent)} THEN priority ELSE {nameof(ReportPriority.High)} END,
                    queue = {nameof(CaseQueue.Admin)}, updated_at = {now}
                WHERE id = {open.Id} AND status IN ({nameof(CaseStatus.Open)}, {nameof(CaseStatus.UnderReview)}) AND NOT ({signal} = ANY (match_signals))
                """, cancellationToken);
            if (joined == 1)
            {
                Audit.Record(db, now, null, "system", "account.returning-terminated", "moderation-case", open.Id.ToString(), signal + ":added");
                return;
            }
            // Closed (or given this signal) meanwhile: look again.
        }
        var item = new ModerationCase
        {
            Id = Guid.NewGuid(), SubjectAccountId = account, Status = CaseStatus.Open, Queue = CaseQueue.Admin, Priority = ReportPriority.High,
            CreatedAt = now, UpdatedAt = now, SystemFlag = flag, MatchSignals = [signal],
        };
        db.ModerationCases.Add(item);
        Audit.Record(db, now, null, "system", "account.returning-terminated", "moderation-case", item.Id.ToString(), signal);
    }

    /// <summary>
    /// PR 650 review: inside a close's or a staff action's transaction, locks the case row (waiting for a match still being
    /// added) and returns the match signals on it now that <paramref name="seen"/> doesn't have. Both refuse while there are any.
    /// </summary>
    public static async Task<List<string>> AddedSinceAsync(SwoovrDbContext db, Guid caseId, IReadOnlyCollection<string> seen, CancellationToken cancellationToken)
    {
        var now = await db.Database.SqlQuery<string[]>($"SELECT match_signals AS \"Value\" FROM moderation_cases WHERE id = {caseId} FOR UPDATE")
            .SingleAsync(cancellationToken);
        return now.Except(seen).ToList();
    }
}
