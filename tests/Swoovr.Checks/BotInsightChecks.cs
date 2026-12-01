using Swoovr.Domain;

/// <summary>D511 (#769), pure: what a turn counts, small-number suppression, and the review marker on drafts from questions.</summary>
static class BotInsightChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(string name, bool condition) { if (!condition) throw new Exception($"Bot insights: {name}"); count++; }
        Check("an answer counts the answer and its topic", BotMetrics.ForTurn(BotOutcomes.Answered, "icebreakers", null).SequenceEqual([(BotMetrics.Answered, "icebreakers"), (BotMetrics.Topic, "icebreakers")]));
        Check("a fallback counts once, not as a topic", BotMetrics.ForTurn(BotOutcomes.Fallback, "fallback", null).SequenceEqual([(BotMetrics.Fallback, "fallback")]));
        Check("an offer counts as offered", BotMetrics.ForTurn(BotOutcomes.HandoffOffered, "handoff", null).Any(m => m.Metric == BotMetrics.HandoffOffered));
        Check("an accepted handoff counts the acceptance", BotMetrics.ForTurn(BotOutcomes.HandoffRequested, "handoff", BotMetrics.HandoffAccepted).Select(m => m.Metric).Contains(BotMetrics.HandoffAccepted));
        Check("an unknown event is ignored", !BotMetrics.ForTurn(BotOutcomes.Answered, null, "rank-member").Any(m => m.Metric == "rank-member"));
        Check("1–4 are suppressed, 0 and 5+ shown", BotMetrics.Shown(1) is null && BotMetrics.Shown(4) is null && BotMetrics.Shown(0) == 0 && BotMetrics.Shown(5) == 5);
        Check("counts are kept 13 months", BotMetrics.Retention.TotalDays is >= 395 and <= 400);
        var draft = BotFlowGraph.ReviewDraft("Line one\nline two " + new string('x', 3000));
        Check("a review draft is one marked line within the limit", draft.StartsWith(BotFlowGraph.ReviewMarker) && !draft.Contains('\n') && draft.Length <= BotFlowGraph.TextMax);
        Console.WriteLine($"PASS: bot insights ({count} checks).");
    }
}
