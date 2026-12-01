namespace Swoovr.Domain;

/// <summary>
/// D511 (#769): one count of what bots did on one day, by bot, mode, flow version, topic and metric. Counts only. It holds no
/// member id and no message text, so nothing here scores a member or touches discovery. Written in the same transaction as the
/// turn it counts (each turn is done once), so retries never double count. Kept 13 months.
/// </summary>
public sealed class BotInsightDay
{
    public DateOnly Day { get; set; }
    public Guid BotAccountId { get; set; }
    /// <summary>"" when the chat had no mode.</summary>
    public string ModeId { get; set; } = "";
    /// <summary>Guid.Empty when no flow answered (the holding reply).</summary>
    public Guid FlowVersionId { get; set; }
    /// <summary>The step's topic (a flow's machine label), or "" for none.</summary>
    public string Topic { get; set; } = "";
    public string Metric { get; set; } = "";
    public int Count { get; set; }
}

public static class BotMetrics
{
    public const string Answered = "answered", Fallback = "fallback", HandoffOffered = "handoff-offered", HandoffAccepted = "handoff-accepted",
        HandoffDeclined = "handoff-declined", HandoffCancelled = "handoff-cancelled", HandoffResolved = "handoff-resolved", Topic = "topic";

    public static readonly IReadOnlyList<string> All = [Answered, Fallback, HandoffOffered, HandoffAccepted, HandoffDeclined, HandoffCancelled, HandoffResolved, Topic];

    public static readonly TimeSpan Retention = TimeSpan.FromDays(397);

    /// <summary>D511: a count of 1–4 is shown as "fewer than 5" (null), as the beta scorecard suppresses small numbers.</summary>
    public const int SuppressBelow = 5;

    public static int? Shown(int count) => count is > 0 and < SuppressBelow ? null : count;

    /// <summary>The metrics one finished turn adds: its outcome, the topic it reached, and a handoff event if one happened.</summary>
    public static IReadOnlyList<(string Metric, string Topic)> ForTurn(string outcome, string? topic, string? handoffEvent, bool unanswered = false)
    {
        List<(string, string)> metrics = [];
        // PR 812 review: text that matched nothing is a fallback even when the fallback step offers a person straight away.
        if (unanswered && outcome != BotOutcomes.Fallback) metrics.Add((Fallback, topic ?? ""));
        var main = outcome switch
        {
            BotOutcomes.Fallback => Fallback,
            BotOutcomes.HandoffOffered => HandoffOffered,
            BotOutcomes.HandoffRequested => null,
            _ => Answered,
        };
        if (main is not null) metrics.Add((main, topic ?? ""));
        if (topic is { Length: > 0 } && outcome != BotOutcomes.Fallback && !unanswered) metrics.Add((Topic, topic));
        if (handoffEvent is not null && All.Contains(handoffEvent)) metrics.Add((handoffEvent, topic ?? ""));
        return metrics;
    }
}
