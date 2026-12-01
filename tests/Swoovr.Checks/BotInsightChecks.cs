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
        Check("PR 812 unanswered text that reaches an escalation fallback counts as a fallback and an offer, not a topic",
            BotMetrics.ForTurn(BotOutcomes.HandoffOffered, "handoff", null, unanswered: true).Select(m => m.Metric).ToHashSet() is var u
            && u.SetEquals([BotMetrics.Fallback, BotMetrics.HandoffOffered]));
        Check("an unknown event is ignored", !BotMetrics.ForTurn(BotOutcomes.Answered, null, "rank-member").Any(m => m.Metric == "rank-member"));
        Check("1–4 are suppressed, 0 and 5+ shown", BotMetrics.Shown(1) is null && BotMetrics.Shown(4) is null && BotMetrics.Shown(0) == 0 && BotMetrics.Shown(5) == 5);
        Check("counts are kept 13 months", BotMetrics.Retention.TotalDays is >= 395 and <= 400);
        var source = Guid.NewGuid();
        var draft = BotFlowGraph.ReviewDraft(source);
        Check("a review draft is one marked line within the limit, pointing at the handoff", draft.StartsWith(BotFlowGraph.ReviewMarker) && !draft.Contains('\n')
            && draft.Length <= BotFlowGraph.TextMax && draft.Contains(source.ToString()));
        var ids = Enumerable.Range(0, 2000).Select(_ => Guid.NewGuid()).ToList();
        Check("draft step ids are valid step ids", ids.All(i => BotCardPolicy.ValidId(Swoovr.Api.Bots.BotDraftScrub.NodeId(i))));
        Check("draft step ids keep the whole handoff id (no collisions)", ids.Select(Swoovr.Api.Bots.BotDraftScrub.NodeId).Distinct().Count() == ids.Count
            && Swoovr.Api.Bots.BotDraftScrub.NodeId(Guid.Parse("00000000-0000-0000-0000-000000000001")) != Swoovr.Api.Bots.BotDraftScrub.NodeId(Guid.Parse("00000000-0000-0000-0000-000000000002")));
        Check("a topic over 64 characters is refused", new BotFlowGraph(1, "m", "m", [new("m", BotNodeKind.Choice, "Pick.", [new("x", "Menu", BotCardAction.Menu)], Topic: new string('t', 65))])
            .Validate().Any(e => e.Contains("topic longer")));
        Console.WriteLine($"PASS: bot insights ({count} checks).");
    }
}
