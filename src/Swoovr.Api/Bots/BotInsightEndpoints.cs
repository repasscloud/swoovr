using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using static Swoovr.Api.Accounts.AccountEndpoints;
using static Swoovr.Api.Accounts.AdminEndpoints;

namespace Swoovr.Api.Bots;

/// <summary>
/// D511 (#769): Admin → Bots → Insights, plus a draft step started from a resolved handoff. Admin only.
///
/// Insights:
/// - counts by bot, mode, flow version, topic and metric, with 1–4 shown as "fewer than 5";
/// - the handoff queue's state;
/// - never message text, never a member, no ranking of people, nothing that touches discovery.
///
/// Draft improvement:
/// - copies a resolved handoff's question into a new draft step marked [REVIEW];
/// - validation refuses to publish while the marker is there, so a person must write the answer, redact the question and
///   publish it themselves; nothing is learned or published automatically.
/// </summary>
public static class BotInsightEndpoints
{
    public const int MaxDays = 400, DefaultDays = 30, RowLimit = 2000;

    public static void Map(WebApplication app)
    {
        var admin = app.MapGroup("/api/admin").RequireAuthorization();
        admin.MapGet("/bot-insights", InsightsAsync);
        admin.MapPost("/bot-handoffs/{id:guid}/draft-improvement", DraftAsync);
    }

    private static async Task<IResult> InsightsAsync(int? days, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, token);
        if (denied is not null) return denied;
        var db = accounts.Db!;
        var now = clock.GetUtcNow();
        var span = Math.Clamp(days ?? DefaultDays, 1, MaxDays);
        var to = DateOnly.FromDateTime(now.UtcDateTime);
        var from = to.AddDays(1 - span);
        var excluded = StaffAccessEndpoints.ExcludedSubjects(db, current!.Account!.Id);
        var grouped = await db.BotInsightDays.AsNoTracking().Where(d => d.Day >= from && d.Day <= to && !excluded.Contains(d.BotAccountId))
            .GroupBy(d => new { d.BotAccountId, d.ModeId, d.FlowVersionId, d.Topic, d.Metric })
            .Select(g => new { g.Key.BotAccountId, g.Key.ModeId, g.Key.FlowVersionId, g.Key.Topic, g.Key.Metric, Count = g.Sum(d => d.Count) })
            .OrderBy(r => r.BotAccountId).ThenBy(r => r.ModeId).ThenBy(r => r.Metric).ThenBy(r => r.Topic).Take(RowLimit + 1).ToListAsync(token);
        // PR 812 review: totals come from the whole period, never from the (possibly cut) detail rows.
        var metricTotals = await db.BotInsightDays.AsNoTracking().Where(d => d.Day >= from && d.Day <= to && !excluded.Contains(d.BotAccountId))
            .GroupBy(d => d.Metric).Select(g => new { Metric = g.Key, Count = g.Sum(d => d.Count) }).ToDictionaryAsync(g => g.Metric, g => g.Count, token);
        var truncated = grouped.Count > RowLimit;
        if (truncated) grouped.RemoveAt(grouped.Count - 1);
        // Issue 894: summaries per bot, mode and topic, also from the whole period, each sum suppressed on its own.
        var period = db.BotInsightDays.AsNoTracking().Where(d => d.Day >= from && d.Day <= to && !excluded.Contains(d.BotAccountId));
        var perBot = await period.GroupBy(d => new { d.BotAccountId, d.Metric }).Select(g => new { g.Key.BotAccountId, g.Key.Metric, Count = g.Sum(d => d.Count) }).ToListAsync(token);
        var perMode = await period.GroupBy(d => new { d.ModeId, d.Metric }).Select(g => new { g.Key.ModeId, g.Key.Metric, Count = g.Sum(d => d.Count) }).ToListAsync(token);
        var perTopic = await period.Where(d => d.Topic != "").GroupBy(d => new { d.Topic, d.Metric }).Select(g => new { g.Key.Topic, g.Key.Metric, Count = g.Sum(d => d.Count) }).ToListAsync(token);
        var bots = grouped.Select(r => r.BotAccountId).Concat(perBot.Select(r => r.BotAccountId)).Distinct().ToList();
        var names = await db.MemberProfiles.AsNoTracking().Where(p => bots.Contains(p.AccountId)).ToDictionaryAsync(p => p.AccountId, p => p.DisplayName, token);
        var versions = grouped.Select(r => r.FlowVersionId).Distinct().ToList();
        var numbers = await db.BotFlowVersions.AsNoTracking().Where(v => versions.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Number, token);
        var rows = grouped.Select(r => new BotInsightRow(r.BotAccountId, names.GetValueOrDefault(r.BotAccountId), r.ModeId.Length == 0 ? null : r.ModeId,
            numbers.TryGetValue(r.FlowVersionId, out var n) ? n : null, r.Topic, r.Metric, BotMetrics.Shown(r.Count))).ToList();
        var totals = BotMetrics.All.ToDictionary(m => m, m => BotMetrics.Shown(metricTotals.GetValueOrDefault(m)));
        var byBot = Groups(perBot.Select(r => (r.BotAccountId.ToString(), names.GetValueOrDefault(r.BotAccountId), r.Metric, r.Count)))
            .OrderBy(g => g.Label ?? "", StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        var byMode = Groups(perMode.Select(r => (r.ModeId, (string?)null, r.Metric, r.Count))).OrderBy(g => g.Key.Length == 0).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        // Ordered by the shown counts only, so the order never ranks counts the page hides ("fewer than 5" sort as one, by name).
        var byTopic = Groups(perTopic.Select(r => (r.Topic, (string?)null, r.Metric, r.Count)))
            .OrderByDescending(g => g.Counts[BotMetrics.Topic] ?? 0).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var handoffs = db.BotHandoffs.AsNoTracking().Where(h => !excluded.Contains(h.MemberAccountId) && !excluded.Contains(h.BotAccountId));
        return Results.Ok(new BotInsightsView(from, to, rows, totals,
            await handoffs.CountAsync(h => h.Status == BotHandoffStatus.Pending, token),
            await handoffs.CountAsync(h => h.Status == BotHandoffStatus.Assigned, token),
            BotMetrics.Shown(await handoffs.CountAsync(h => h.Status == BotHandoffStatus.Resolved && h.ClosedAt >= start, token)),
            BotMetrics.Shown(await handoffs.CountAsync(h => h.Status == BotHandoffStatus.Cancelled && h.ClosedAt >= start, token)), truncated, byBot, byMode, byTopic));
    }

    /// <summary>Issue 894: one summary line per key with every metric (0 when none), each sum suppressed like the rows (D511).</summary>
    private static IEnumerable<BotInsightGroup> Groups(IEnumerable<(string Key, string? Label, string Metric, int Count)> sums) =>
        sums.GroupBy(r => r.Key).Select(g => new BotInsightGroup(g.Key, g.First().Label,
            BotMetrics.All.ToDictionary(m => m, m => BotMetrics.Shown(g.Where(r => r.Metric == m).Sum(r => r.Count)))));

    private static async Task<IResult> DraftAsync(Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, token);
        if (denied is not null) return denied;
        var (db, me, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
        if (!current.RecentlyAuthenticated(now)) return Problem(StatusCodes.Status403Forbidden, ProblemCodes.StaleSession, "Sign in again to do this.");
        var peek = await db.BotHandoffs.AsNoTracking().Where(h => h.Id == id).Select(h => (Guid?)h.MemberAccountId).SingleOrDefaultAsync(token);
        if (peek is null) return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That conversation isn't available.");
        // PR 812 review: the member's lifecycle lease and the preservation barrier are held from reading the question to saving
        // the draft, so retention (exclusive barrier) or account deletion can't erase the source in between and miss the copy.
        await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, peek.Value, token);
        await using var barrier = await Retention.PreservationLease.SharedAsync(db, token);
        var handoff = await db.BotHandoffs.AsNoTracking().SingleOrDefaultAsync(h => h.Id == id, token);
        if (handoff is null || await StaffAccessEndpoints.ExcludedAsync(db, me, [handoff.MemberAccountId, handoff.BotAccountId], token))
            return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That conversation isn't available.");
        if (handoff.Status != BotHandoffStatus.Resolved || handoff.Question is null)
            return Problem(StatusCodes.Status409Conflict, BotHandoffCodes.Closed, "Only a resolved question that hasn't been erased can start a draft.");
        var mode = handoff.ModeId;
        var assigned = mode is null ? null : await db.BotFlowAssignments.Where(a => a.BotAccountId == handoff.BotAccountId && a.ModeId == mode).Select(a => (Guid?)a.FlowId).SingleOrDefaultAsync(token);
        var key = mode is null ? null : BotFlowStore.StarterKey(mode);
        var flowId = assigned ?? await db.BotFlows.Where(f => f.Key == key).Select(f => (Guid?)f.Id).SingleOrDefaultAsync(token);
        if (flowId is null) return Problem(StatusCodes.Status409Conflict, ProblemCodes.NotAvailable, "This bot has no conversation flow for that mode.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM bot_flows WHERE id = {flowId} FOR UPDATE", token);
        var draft = await db.BotFlowVersions.SingleOrDefaultAsync(v => v.FlowId == flowId && v.Status == BotFlowStatus.Draft, token);
        if (draft is null)
        {
            var published = await db.BotFlowVersions.AsNoTracking().Where(v => v.FlowId == flowId && v.Status == BotFlowStatus.Published).SingleOrDefaultAsync(token);
            if (published is null) return Problem(StatusCodes.Status409Conflict, ProblemCodes.NotAvailable, "Publish the flow before drafting improvements.");
            var number = await db.BotFlowVersions.Where(v => v.FlowId == flowId).MaxAsync(v => v.Number, token);
            draft = new BotFlowVersion { Id = Guid.NewGuid(), FlowId = flowId.Value, Number = number + 1, Status = BotFlowStatus.Draft, Graph = published.Graph, CreatedAt = now, CreatedBy = me, Revision = 1 };
            db.BotFlowVersions.Add(draft);
        }
        if (BotFlowGraph.Parse(draft.Graph) is not { } graph) return Problem(StatusCodes.Status409Conflict, ProblemCodes.NotAvailable, "The draft can't be read; fix it in the editor first.");
        var nodeId = BotDraftScrub.NodeId(handoff.Id);
        if (graph.Node(nodeId) is null)
        {
            var step = new BotNode(nodeId, BotNodeKind.Information, BotFlowGraph.ReviewDraft(handoff.Id), [new("menu", "Main menu", BotCardAction.Menu)], Topic: "review");
            draft.Graph = (graph with { Nodes = [.. graph.Nodes, step] }).Write();
            draft.Revision++;
        }
        // Ids only: the question is never copied into the draft (PR 812 review) or the audit.
        Audit.Record(db, now, me, "account", "bot.flow-draft-from-handoff", "bot-flow", flowId.Value.ToString(), nodeId);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return Results.Ok(new BotDraftImprovementView(flowId.Value, draft.Id, nodeId));
    }
}
