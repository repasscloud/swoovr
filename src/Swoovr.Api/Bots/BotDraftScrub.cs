using Microsoft.EntityFrameworkCore;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Bots;

/// <summary>
/// D511 (PR 812 review): a draft step started from a handoff (<c>review-&lt;first 8 hex of the handoff id&gt;</c>) holds that member's
/// question until a person rewrites it. While the step still carries the <see cref="BotFlowGraph.ReviewMarker"/>, the copy follows
/// the source: when the question is erased by retention, or the member's account is deleted, the step is removed from every
/// draft. A step an Admin has rewritten (no marker) is staff copy and stays.
/// </summary>
public static class BotDraftScrub
{
    public static string NodeId(Guid handoff) => "review-" + handoff.ToString("N")[..8];

    public static async Task<int> RemoveAsync(SwoovrDbContext db, IReadOnlyCollection<Guid> handoffs, CancellationToken token)
    {
        if (handoffs.Count == 0) return 0;
        var ids = handoffs.Select(NodeId).ToHashSet(StringComparer.Ordinal);
        var removed = 0;
        foreach (var draft in await db.BotFlowVersions.Where(v => v.Status == BotFlowStatus.Draft).ToListAsync(token))
        {
            if (BotFlowGraph.Parse(draft.Graph) is not { } graph) continue;
            var keep = graph.Nodes.Where(n => !(ids.Contains(n.Id) && n.Text.Contains(BotFlowGraph.ReviewMarker, StringComparison.Ordinal))).ToList();
            if (keep.Count == graph.Nodes.Count) continue;
            removed += graph.Nodes.Count - keep.Count;
            draft.Graph = (graph with { Nodes = keep }).Write();
            draft.Revision++;
        }
        if (removed > 0) await db.SaveChangesAsync(token);
        return removed;
    }
}
