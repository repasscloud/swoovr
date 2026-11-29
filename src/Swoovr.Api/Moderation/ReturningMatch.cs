using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Moderation;

/// <summary>
/// D465 (#373, D191/D171/#87, F6 CONFIRMED 29 November 2026): a member whose verified identity, mobile or email matches a
/// terminated member's is flagged for manual staff review. A match is a lead, never proof, and nothing is blocked.
/// There is one open case per member, so a match on a member who already has one is added to it (raised to High, in the
/// admin queue) rather than dropped. The caller saves.
/// </summary>
public static class ReturningMatch
{
    public static readonly IReadOnlyDictionary<string, string> Flags = new Dictionary<string, string>
    {
        ["identity"] = "returning-terminated-identity", ["phone"] = "returning-terminated-phone", ["email"] = "returning-terminated",
    };

    public static async Task FlagAsync(SwoovrDbContext db, Guid account, string signal, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!Flags.TryGetValue(signal, out var flag)) throw new ArgumentOutOfRangeException(nameof(signal));
        var open = await db.ModerationCases.SingleOrDefaultAsync(c => c.SubjectAccountId == account && (c.Status == CaseStatus.Open || c.Status == CaseStatus.UnderReview), cancellationToken);
        if (open is null)
        {
            var item = new ModerationCase
            {
                Id = Guid.NewGuid(), SubjectAccountId = account, Status = CaseStatus.Open, Queue = CaseQueue.Admin, Priority = ReportPriority.High,
                CreatedAt = now, UpdatedAt = now, SystemFlag = flag, MatchSignals = [signal],
            };
            db.ModerationCases.Add(item);
            Audit.Record(db, now, null, "system", "account.returning-terminated", "moderation-case", item.Id.ToString(), signal);
            return;
        }
        if (open.MatchSignals.Contains(signal)) return;
        // Already open for something else: the match joins it, at High or above in the admin queue, where returning matches are decided.
        open.MatchSignals = [.. open.MatchSignals, signal];
        (open.Priority, open.Queue, open.UpdatedAt) = (open.Priority == ReportPriority.Urgent ? ReportPriority.Urgent : ReportPriority.High, CaseQueue.Admin, now);
        Audit.Record(db, now, null, "system", "account.returning-terminated", "moderation-case", open.Id.ToString(), signal + ":added");
    }
}
