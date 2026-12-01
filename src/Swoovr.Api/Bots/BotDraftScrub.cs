using Microsoft.EntityFrameworkCore;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Bots;

/// <summary>
/// D511 (PR 812 review): a draft step started from a handoff (<c>review-&lt;first 8 hex of the handoff id&gt;</c>) holds that member's
/// question until a person rewrites it. While the step still carries the <see cref="BotFlowGraph.ReviewMarker"/>, it follows its
/// source: once the handoff's question is gone (erased by retention, or the account deleted), the sweep removes the step from
/// every draft.
/// - A step an Admin has rewritten (no marker) is staff copy and stays.
/// - Each draft is rewritten under its flow's row lock (the lock drafting takes), with a single update, so a stale graph is
///   never saved over the sweep.
/// - The sweep runs on every retention run, so a cleanup an interruption missed is done next time.
/// </summary>
public static class BotDraftScrub
{
    public const string Prefix = "review-";

    public static string NodeId(Guid handoff) => Prefix + handoff.ToString("N")[..8];

    public static async Task<int> SweepAsync(SwoovrDbContext db, CancellationToken token)
    {
        var drafts = await db.BotFlowVersions.AsNoTracking().Where(v => v.Status == BotFlowStatus.Draft).Select(v => new { v.Id, v.FlowId }).ToListAsync(token);
        if (drafts.Count == 0) return 0;
        var live = (await db.BotHandoffs.AsNoTracking().Where(h => h.Question != null).Select(h => h.Id).ToListAsync(token)).Select(NodeId).ToHashSet(StringComparer.Ordinal);
        var removed = 0;
        foreach (var draft in drafts)
        {
            var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
            try
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM bot_flows WHERE id = {draft.FlowId} FOR UPDATE", token);
                var json = await db.BotFlowVersions.AsNoTracking().Where(v => v.Id == draft.Id && v.Status == BotFlowStatus.Draft).Select(v => v.Graph).SingleOrDefaultAsync(token);
                if (json is not null && BotFlowGraph.Parse(json) is { } graph)
                {
                    var keep = graph.Nodes.Where(n => !(n.Id.StartsWith(Prefix, StringComparison.Ordinal) && !live.Contains(n.Id)
                        && n.Text.Contains(BotFlowGraph.ReviewMarker, StringComparison.Ordinal))).ToList();
                    if (keep.Count != graph.Nodes.Count)
                    {
                        var written = (graph with { Nodes = keep }).Write();
                        await db.BotFlowVersions.Where(v => v.Id == draft.Id && v.Status == BotFlowStatus.Draft)
                            .ExecuteUpdateAsync(u => u.SetProperty(v => v.Graph, written).SetProperty(v => v.Revision, v => v.Revision + 1), token);
                        removed += graph.Nodes.Count - keep.Count;
                    }
                }
                if (own is not null) await own.CommitAsync(token);
            }
            finally { if (own is not null) await own.DisposeAsync(); }
        }
        return removed;
    }
}
