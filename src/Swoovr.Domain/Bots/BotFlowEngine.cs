namespace Swoovr.Domain;

/// <summary>A flow version as the engine sees it: its id and parsed graph.</summary>
public sealed record BotFlowRef(Guid VersionId, BotFlowGraph Graph);

/// <summary>What one turn did: the bot's outputs, where the chat now stands, the outcome (<see cref="BotOutcomes"/>) and the topic
/// reached (a step's Topic, for insights, D511).</summary>
public sealed record BotFlowStep(IReadOnlyList<BotOutput> Outputs, Guid VersionId, string? NodeId, string Outcome, string? Topic, bool HandoffRequested = false,
    bool HandoffCancelled = false, bool HandoffDeclined = false, bool Unanswered = false);

/// <summary>
/// D508 (#766): runs one turn of a structured conversation. Pure and deterministic: the same flow, step and input always give the
/// same answer. It never invents text; everything it says is the flow's authored copy or <see cref="BotCopy"/>.
///
/// How input is read:
/// - A card choice follows its option.
/// - Typed text that picks the open card's option (a number or label) or an option alias does the same.
/// - Otherwise, typed text matching exactly one topic's keywords goes to that topic.
/// - Otherwise it gets the flow's fallback, which says the bot can't answer and offers the menu and a person. Nothing is guessed.
/// - A photo or other media gets the can't-read line and the current card again.
///
/// Version policy: a chat stays on its pinned version, and moves to the latest published one whenever it goes back to the main
/// menu, restarts or ends (and when its pinned version or step is gone).
/// </summary>
public static class BotFlowEngine
{
    public static BotFlowStep Run(BotTurnContext context, BotFlowRef? pinned, BotFlowRef latest, bool handoffPending = false, bool handoffAvailable = true)
    {
        var env = new Env(context, handoffPending, handoffAvailable);
        var flow = pinned is not null && pinned.Graph.Node(context.NodeId) is not null ? pinned : null;
        var node = flow?.Graph.Node(context.NodeId);
        List<BotOutput> outputs = [];
        switch (context.Input.Kind)
        {
            case BotInputKind.Media:
                outputs.Add(new BotTextOutput(BotCopy.CantRead));
                return node is null ? Render(latest, latest.Graph.Entry, outputs, env, BotOutcomes.Fallback)
                    : Render(flow!, node.Id, outputs, env, BotOutcomes.Fallback);
            case BotInputKind.Choice:
                var chosen = node?.Options?.FirstOrDefault(o => o.Id == context.Input.OptionId);
                return chosen is null ? Render(latest, latest.Graph.Entry, outputs, env, BotOutcomes.Answered)
                    : Follow(chosen, flow!, node!, latest, outputs, env);
        }
        var text = context.Input.Text;
        if (!handoffAvailable && node?.Kind == BotNodeKind.Escalation) node = null;
        if (node is not null && Typed(text, node, context.OpenCard) is { } typed) return Follow(typed, flow!, node, latest, outputs, env);
        var within = flow ?? latest;
        if (Topic(within.Graph, text) is { } topic) return Render(within, topic.Id, outputs, env, BotOutcomes.Answered);
        // A first message in a chat with no step yet (including chats from before flows existed) gets the menu, never a replayed greeting.
        // "menu", "help" or a greeting at any time shows the main menu.
        if (Greeting(BotCardPolicy.Normalise(text)))
        {
            if (node is null) outputs.Add(new BotTextOutput(BotCopy.MenuLead));
            return Render(latest, latest.Graph.Entry, outputs, env, BotOutcomes.Answered);
        }
        // PR 787 review: the text matched nothing, whatever the fallback step is (an escalation fallback offers consent straight away),
        // so the handoff steps can remember it as the question to pass on.
        return Render(within, within.Graph.Fallback, outputs, env, BotOutcomes.Fallback) with { Unanswered = true };
    }

    /// <summary>
    /// The main menu, for the welcome at accept (D508) and a chat's first step. PR 786 review: handoff options are hidden unless
    /// the caller says handoff can complete (the same gate as the structured provider).
    /// </summary>
    public static BotFlowStep Menu(BotFlowRef latest, string? mode, bool handoffAvailable = false) =>
        Render(latest, latest.Graph.Entry, [], new Env(new BotTurnContext(Guid.Empty, Guid.Empty, Guid.Empty, mode, null, null, new BotTurnInput(BotInputKind.Text, null)), false, handoffAvailable), BotOutcomes.Answered);

    /// <summary>D509 (#767): a step as a chat would show it (and any steps that follow by themselves), for the Admin preview.</summary>
    public static BotFlowStep Show(BotFlowRef flow, string nodeId, string? mode, bool handoffAvailable = true) =>
        Render(flow, nodeId, [], new Env(new BotTurnContext(Guid.Empty, Guid.Empty, Guid.Empty, mode, null, null, new BotTurnInput(BotInputKind.Text, null)), false, handoffAvailable), BotOutcomes.Answered);

    /// <summary>What a turn knows besides the flow: the chat, whether a question is with the team, and whether handoff is switched on (D510).</summary>
    private sealed record Env(BotTurnContext Context, bool HandoffPending, bool HandoffAvailable);

    private static BotFlowStep Follow(BotNodeOption option, BotFlowRef flow, BotNode node, BotFlowRef latest, List<BotOutput> outputs, Env env)
    {
        switch (option.Action)
        {
            case BotCardAction.Goto: return Render(flow, option.Target!, outputs, env, BotOutcomes.Answered);
            case BotCardAction.Back:
                // PR 786 review: back to the main menu is the main menu, so it moves to the newest version like the menu option does.
                var back = node.Back ?? flow.Graph.Entry;
                return back == flow.Graph.Entry ? Render(latest, latest.Graph.Entry, outputs, env, BotOutcomes.Answered) : Render(flow, back, outputs, env, BotOutcomes.Answered);
            case BotCardAction.Menu:
            case BotCardAction.Restart: return Render(latest, latest.Graph.Entry, outputs, env, BotOutcomes.Answered);
            case BotCardAction.End:
                outputs.Add(new BotTextOutput(BotCopy.Goodbye));
                return new BotFlowStep(outputs, latest.VersionId, null, BotOutcomes.Answered, null);
            case BotCardAction.HandoffOffer or BotCardAction.HandoffAccept when !env.HandoffAvailable:
                outputs.Add(new BotTextOutput(BotCopy.HandoffUnavailable));
                return Render(latest, latest.Graph.Entry, outputs, env, BotOutcomes.Fallback);
            case BotCardAction.HandoffOffer:
                var escalation = flow.Graph.Nodes.FirstOrDefault(n => n.Kind == BotNodeKind.Escalation);
                return escalation is null ? Render(flow, flow.Graph.Fallback, outputs, env, BotOutcomes.Fallback)
                    : Render(flow, escalation.Id, outputs, env, BotOutcomes.HandoffOffered);
            case BotCardAction.HandoffAccept:
                // D510: the responder creates the handoff (with the member's consent, once) and says what happens next.
                return new BotFlowStep(outputs, flow.VersionId, node.Id, BotOutcomes.HandoffRequested, node.Topic, HandoffRequested: true);
            case BotCardAction.HandoffDecline:
                outputs.Add(new BotTextOutput(BotCopy.HandoffDeclined));
                return Render(latest, latest.Graph.Entry, outputs, env, BotOutcomes.Answered) with { HandoffDeclined = true };
            case BotCardAction.HandoffCancel:
                outputs.Add(new BotTextOutput(BotCopy.HandoffCancelled));
                return Render(latest, latest.Graph.Entry, outputs, env, BotOutcomes.Answered) with { HandoffCancelled = true };
            default: return Render(latest, latest.Graph.Entry, outputs, env, BotOutcomes.Answered);
        }
    }

    /// <summary>Says a step (and any that follow by themselves), stopping at the first step that waits for the member.</summary>
    private static BotFlowStep Render(BotFlowRef flow, string start, List<BotOutput> outputs, Env env, string outcome)
    {
        var id = start;
        string? topic = null;
        for (var step = 0; step <= BotFlowGraph.MaxAutoSteps; step++)
        {
            var node = flow.Graph.Node(id);
            if (node is null) break;
            topic ??= node.Topic;
            switch (node.Kind)
            {
                case BotNodeKind.Message:
                    outputs.Add(new BotTextOutput(node.Text));
                    id = node.Next!;
                    continue;
                case BotNodeKind.Condition:
                    id = node.Branches!.FirstOrDefault(b => Holds(b.When, env.Context.ModeId, env.HandoffPending))?.Next ?? node.Else!;
                    continue;
                case BotNodeKind.End:
                    outputs.Add(new BotTextOutput(node.Text));
                    return new BotFlowStep(outputs, flow.VersionId, null, outcome, topic);
                case BotNodeKind.Escalation when env.HandoffAvailable:
                    outputs.Add(BotFlowGraph.Card(node).Card);
                    return new BotFlowStep(outputs, flow.VersionId, node.Id, BotOutcomes.HandoffOffered, topic);
                case BotNodeKind.Escalation:
                    outputs.Add(new BotTextOutput(BotCopy.HandoffUnavailable));
                    id = flow.Graph.Entry;
                    continue;
                default:
                    outputs.Add(CardOrText(node, env.HandoffAvailable));
                    return new BotFlowStep(outputs, flow.VersionId, node.Id, id == flow.Graph.Fallback ? BotOutcomes.Fallback : outcome, topic);
            }
        }
        // Validation stops this ever happening; if it does, the menu is the safe answer.
        outputs.Add(CardOrText(flow.Graph.Node(flow.Graph.Entry)!, env.HandoffAvailable));
        return new BotFlowStep(outputs, flow.VersionId, flow.Graph.Entry, BotOutcomes.Fallback, null);
    }

    /// <summary>A step's card, without its handoff options while handoff is switched off (D510); text when it has no options left.</summary>
    private static BotOutput CardOrText(BotNode node, bool handoffAvailable)
    {
        var card = BotFlowGraph.Card(node).Card;
        if (!handoffAvailable) card = card with { Options = card.Options.Where(o => o.Action is not (BotCardAction.HandoffOffer or BotCardAction.HandoffAccept)).ToList() };
        return card.Options.Count > 0 ? card : new BotTextOutput(node.Text);
    }

    private static bool Holds(string when, string? mode, bool handoffPending) => when switch
    {
        "handoff:pending" => handoffPending,
        "handoff:none" => !handoffPending,
        _ => when.StartsWith("mode:", StringComparison.Ordinal) && when[5..] == mode,
    };

    /// <summary>Typed text that picks an option: the open card's number or label, or exactly one option's alias in the text.</summary>
    private static BotNodeOption? Typed(string? text, BotNode node, IReadOnlyList<BotCardOption>? openCard)
    {
        var options = node.Options ?? [];
        if (openCard is not null && BotCardPolicy.Typed(text, openCard) is { } picked) return options.FirstOrDefault(o => o.Id == picked.Id);
        if (BotCardPolicy.Typed(text, BotFlowGraph.Card(node).Card.Options) is { } own) return options.FirstOrDefault(o => o.Id == own.Id);
        var said = " " + BotCardPolicy.Normalise(text) + " ";
        // "back" or "go back" always means the step's back option.
        if (said is " back " or " go back " && options.FirstOrDefault(o => o.Action == BotCardAction.Back) is { } back) return back;
        // PR 787 review (P1): consent to share a question needs an explicit answer (the button, its number or label, or an alias
        // on its own), never a word inside a longer message such as "what happens if I say yes?".
        var matches = options.Where(o => o.Action != BotCardAction.Link && (o.Aliases ?? []).Any(a => o.Action == BotCardAction.HandoffAccept
            ? said.Trim() == BotCardPolicy.Normalise(a)
            : said.Contains(" " + BotCardPolicy.Normalise(a) + " ", StringComparison.Ordinal))).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>
    /// The one topic whose keywords appear in the text as whole words. When several match, the one with the longest matching
    /// keyword wins if it is the only one; otherwise nothing does (ambiguous text gets the fallback, never a guess).
    /// </summary>
    public static BotNode? Topic(BotFlowGraph graph, string? text)
    {
        var said = " " + BotCardPolicy.Normalise(text) + " ";
        if (said.Trim().Length == 0) return null;
        var hits = graph.Nodes.Where(n => n.Keywords is { Count: > 0 })
            .Select(n => (Node: n, Best: n.Keywords!.Select(BotCardPolicy.Normalise).Where(k => k.Length > 0 && said.Contains(" " + k + " ", StringComparison.Ordinal))
                .Select(k => k.Length).DefaultIfEmpty(0).Max()))
            .Where(h => h.Best > 0).ToList();
        if (hits.Count == 0) return null;
        var longest = hits.Max(h => h.Best);
        var top = hits.Where(h => h.Best == longest).ToList();
        return top.Count == 1 ? top[0].Node : null;
    }

    private static readonly HashSet<string> Greetings = ["hi", "hello", "hey", "hiya", "g day", "gday", "yo", "morning", "good morning", "good afternoon", "good evening",
        "menu", "help", "start", "options", "what can you do", "hi there", "hello there", "hey there"];

    private static bool Greeting(string said) => said.Length == 0 || Greetings.Contains(said);
}
