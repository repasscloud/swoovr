using Microsoft.EntityFrameworkCore;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Bots;

/// <summary>
/// D511 (#769): adds to the day's counts inside the caller's transaction, so a count is kept exactly when the turn (or staff
/// action) it counts is: a rolled-back attempt adds nothing, and a turn is finished once. Counts only, never text or member ids.
/// </summary>
public static class BotInsightsRecorder
{
    public static async Task CountAsync(SwoovrDbContext db, DateTimeOffset now, Guid bot, string? mode, Guid? flowVersion, string metric, string? topic, CancellationToken token)
    {
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        // PR 812 review: the key columns are bounded; validation limits topics, and this keeps a count from ever failing a reply.
        topic = topic is { Length: > BotFlowGraph.TopicMax } ? topic[..BotFlowGraph.TopicMax] : topic;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO bot_insight_days (day, bot_account_id, mode_id, flow_version_id, topic, metric, count)
            VALUES ({day}, {bot}, {mode ?? ""}, {flowVersion ?? Guid.Empty}, {topic ?? ""}, {metric}, 1)
            ON CONFLICT (day, bot_account_id, mode_id, flow_version_id, topic, metric) DO UPDATE SET count = bot_insight_days.count + 1
            """, token);
    }

    public static async Task TurnAsync(SwoovrDbContext db, DateTimeOffset now, Guid bot, string? mode, BotTurnResult result, CancellationToken token)
    {
        foreach (var (metric, topic) in BotMetrics.ForTurn(result.Outcome, result.Topic, result.Event, result.Unanswered))
            await CountAsync(db, now, bot, mode, result.FlowVersionId, metric, topic, token);
    }
}
