using System.Text.Json;
using System.Text.Json.Serialization;

namespace Swoovr.Domain;

public enum BotFlowStatus { Draft, Published, Retired }

/// <summary>
/// D508 (#766): a conversation flow for one mode, under a stable key ("starter-dating" for the seeded ones). It has numbered
/// versions; bots use the newest published one for their mode unless an Admin assigned another flow (<see cref="BotFlowAssignment"/>).
/// </summary>
public sealed class BotFlow
{
    public Guid Id { get; set; }
    public string Key { get; set; } = "";
    public string ModeId { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// D508: one version of a flow. A draft can change (with <see cref="Revision"/> for concurrent edits); a published version never
/// does (code refuses it and a database trigger backs that up), so chats pinned to it behave the same until they move on.
/// Publishing a newer version retires the previous published one. <see cref="SeedHash"/> marks a version written by the seed.
/// </summary>
public sealed class BotFlowVersion
{
    public Guid Id { get; set; }
    public Guid FlowId { get; set; }
    public int Number { get; set; }
    public BotFlowStatus Status { get; set; }
    /// <summary>The graph as JSON (<see cref="BotFlowGraph"/>).</summary>
    public string Graph { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public Guid? PublishedBy { get; set; }
    public long Revision { get; set; }
    public string? SeedHash { get; set; }
}

/// <summary>D508: an Admin's choice of flow for one bot in one mode; without one, the mode's starter flow answers.</summary>
public sealed class BotFlowAssignment
{
    public Guid BotAccountId { get; set; }
    public string ModeId { get; set; } = "";
    public Guid FlowId { get; set; }
    public DateTimeOffset AssignedAt { get; set; }
    public Guid? AssignedBy { get; set; }
}

/// <summary>
/// D508: what a step does.
/// - Message: says its text, then moves on to Next by itself.
/// - Choice: a card of options (a menu or a topic).
/// - Information: an answer with its options.
/// - Question: asks the member to type; the text is matched against the flow's topics.
/// - Condition: moves by itself on the chat's mode or handoff state.
/// - Escalation: offers a person (D510).
/// - End: closes the conversation politely.
/// - Delegate: reserved for a future provider (#770, Q216) and always refused.
/// </summary>
public enum BotNodeKind { Message, Choice, Information, Question, Condition, Escalation, End, Delegate }

/// <summary>One option on a step's card. Aliases are extra words a member might type to pick it.</summary>
public sealed record BotNodeOption(string Id, string Label, BotCardAction Action, string? Target = null, IReadOnlyList<string>? Aliases = null);

/// <summary>A condition's branch: "mode:dating", "handoff:pending" or "handoff:none", and the step it leads to.</summary>
public sealed record BotBranch(string When, string Next);

/// <summary>
/// One step. Text is what the bot says (a card's prompt when it has options). Keywords make it a topic that typed text can reach
/// from anywhere in the flow. Back is the step a "back" option returns to. Topic is a short machine label for insights (D511).
/// </summary>
public sealed record BotNode(string Id, BotNodeKind Kind, string Text, IReadOnlyList<BotNodeOption>? Options = null, string? Next = null,
    IReadOnlyList<string>? Keywords = null, string? Back = null, IReadOnlyList<BotBranch>? Branches = null, string? Else = null, string? Topic = null);

/// <summary>
/// D508: a flow's graph. Entry is the main menu; Fallback answers what the flow can't (and offers a person); Nodes are the steps.
/// </summary>
public sealed record BotFlowGraph(int Schema, string Entry, string Fallback, IReadOnlyList<BotNode> Nodes)
{
    public const int CurrentSchema = 1, MaxNodes = 200, MaxAutoSteps = 5, TextMax = 1500, KeywordMax = 40, MaxKeywords = 20;
    /// <summary>D511: marks a step drafted from a member's question; a flow can't be published while any step still carries it.</summary>
    public const string ReviewMarker = "[REVIEW]";
    /// <summary>PR 812 review: a step's topic is an insight key (bot_insight_days.topic), at most 64 characters.</summary>
    public const int TopicMax = 64;

    /// <summary>
    /// The text of a step drafted from a resolved handoff: the marker, what to do, and where to read the question. PR 812 review:
    /// never the member's words. A draft is readable by any Admin in the flow editor, so the question stays in Bot conversations,
    /// behind the handoff's own access rules (conflict exclusion, recent sign-in, sensitive-access log, MFA).
    /// </summary>
    public static string ReviewDraft(Guid handoffId) =>
        ReviewMarker + $" Write a general answer here, with nothing personal in it, then remove this marker. The question is in Admin → Bot conversations → Resolved (/bot-conversations?status=resolved&id={handoffId}).";

    /// <summary>PR 784 review: the most messages one step and the steps that follow it by themselves may send in one turn.</summary>
    public const int MaxRenderedOutputs = 6;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    public static BotFlowGraph? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<BotFlowGraph>(json, Json); }
        catch (JsonException) { return null; }
    }

    public string Write() => JsonSerializer.Serialize(this, Json);

    public BotNode? Node(string? id) => id is null ? null : Nodes.FirstOrDefault(n => n.Id == id);

    /// <summary>
    /// Every problem that stops a graph being published, as short machine-readable messages ("node 'x': …"). Checks:
    /// - the schema; unique, valid step ids; that the entry and fallback steps exist;
    /// - that every reference resolves (next, back, branches, else, goto options);
    /// - that every step is reachable; text limits, and cards a bot could send;
    /// - that steps which move on by themselves stop within <see cref="MaxAutoSteps"/>, so no loop runs without the member;
    /// - that no step is a Delegate;
    /// - that every choice and information step offers a way back or to the main menu.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];
        if (Schema != CurrentSchema) errors.Add("schema: unsupported version");
        if (Nodes is null || Nodes.Count == 0) { errors.Add("nodes: none"); return errors; }
        if (Nodes.Count > MaxNodes) errors.Add($"nodes: more than {MaxNodes}");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in Nodes)
        {
            if (!BotCardPolicy.ValidId(node.Id)) errors.Add($"node '{node.Id}': invalid id");
            else if (!ids.Add(node.Id)) errors.Add($"node '{node.Id}': duplicate id");
        }
        if (Node(Entry) is not { } entry) errors.Add("entry: missing");
        else if (entry.Kind is not (BotNodeKind.Choice or BotNodeKind.Information)) errors.Add("entry: must be a choice step");
        if (Node(Fallback) is null) errors.Add("fallback: missing");
        bool Exists(string? id) => id is not null && ids.Contains(id);
        foreach (var node in Nodes)
        {
            var at = $"node '{node.Id}'";
            if (node.Kind == BotNodeKind.Delegate) errors.Add($"{at}: delegation to another provider is not available");
            if (node.Topic is { Length: > TopicMax }) errors.Add($"{at}: topic longer than {TopicMax} characters");
            if (node.Text.Contains(ReviewMarker, StringComparison.Ordinal) || (node.Options ?? []).Any(o => o.Label.Contains(ReviewMarker, StringComparison.Ordinal)))
                errors.Add($"{at}: still marked {ReviewMarker}; write the answer and redact the question first");
            if (node.Kind != BotNodeKind.Condition && (MessagingPolicy.CleanText(node.Text) != node.Text || node.Text.Length > TextMax)) errors.Add($"{at}: text must be 1–{TextMax} clean characters");
            var options = node.Options ?? [];
            switch (node.Kind)
            {
                case BotNodeKind.Message:
                    if (!Exists(node.Next)) errors.Add($"{at}: next is missing");
                    if (options.Count > 0) errors.Add($"{at}: a message has no options");
                    break;
                case BotNodeKind.Question:
                    if (options.Count > 0 && !Card(node).Valid) errors.Add($"{at}: options aren't a valid card");
                    break;
                case BotNodeKind.Condition:
                    if (node.Branches is not { Count: > 0 } branches) errors.Add($"{at}: no branches");
                    else foreach (var b in branches)
                        {
                            if (!ValidWhen(b.When)) errors.Add($"{at}: unknown condition '{b.When}'");
                            if (!Exists(b.Next)) errors.Add($"{at}: branch '{b.When}' goes nowhere");
                        }
                    if (!Exists(node.Else)) errors.Add($"{at}: else is missing");
                    break;
                case BotNodeKind.End:
                    if (options.Count > 0) errors.Add($"{at}: an end has no options");
                    break;
                case BotNodeKind.Choice or BotNodeKind.Information or BotNodeKind.Escalation:
                    if (options.Count == 0) errors.Add($"{at}: no options");
                    else if (!Card(node).Valid) errors.Add($"{at}: options aren't a valid card (1–8 options, ids, labels, targets)");
                    if (node.Kind != BotNodeKind.Escalation && node.Id != Entry && !options.Any(o => o.Action is BotCardAction.Menu or BotCardAction.Back))
                        errors.Add($"{at}: needs a back or main menu option");
                    break;
            }
            foreach (var o in options)
            {
                if (o.Action == BotCardAction.Goto && !Exists(o.Target)) errors.Add($"{at}: option '{o.Id}' goes to a missing step");
                if (o.Action == BotCardAction.HandoffOffer && !Nodes.Any(n => n.Kind == BotNodeKind.Escalation)) errors.Add($"{at}: option '{o.Id}' offers a person but the flow has no escalation step");
                if (o.Action == BotCardAction.Back && !Exists(node.Back)) errors.Add($"{at}: option '{o.Id}' goes back but the step has no back");
                foreach (var alias in o.Aliases ?? []) if (BotCardPolicy.Normalise(alias) is { Length: 0 or > KeywordMax }) errors.Add($"{at}: option '{o.Id}' has an empty or long alias");
            }
            if (node.Back is not null && !Exists(node.Back)) errors.Add($"{at}: back goes to a missing step");
            if (node.Keywords is { } keywords)
            {
                if (keywords.Count > MaxKeywords) errors.Add($"{at}: more than {MaxKeywords} keywords");
                foreach (var k in keywords) if (BotCardPolicy.Normalise(k) is { Length: 0 or > KeywordMax }) errors.Add($"{at}: empty or long keyword");
            }
        }
        if (errors.Count > 0) return errors;
        // Every step reachable from the entry or the fallback.
        var reached = new HashSet<string>(StringComparer.Ordinal);
        // PR 786 review: typed text reaches a topic's keywords from anywhere (BotFlowEngine.Topic), so those steps are entry points too.
        var queue = new Queue<string>([Entry, Fallback, .. Nodes.Where(n => n.Keywords is { Count: > 0 }).Select(n => n.Id)]);
        while (queue.TryDequeue(out var id))
        {
            if (!reached.Add(id) || Node(id) is not { } node) continue;
            foreach (var next in Edges(node)) queue.Enqueue(next);
            // "Ask the Swoovr team" opens the flow's escalation step (BotFlowEngine).
            if ((node.Options ?? []).Any(o => o.Action == BotCardAction.HandoffOffer))
                foreach (var escalation in Nodes.Where(n => n.Kind == BotNodeKind.Escalation)) queue.Enqueue(escalation.Id);
        }
        foreach (var node in Nodes.Where(n => !reached.Contains(n.Id))) errors.Add($"node '{node.Id}': unreachable");
        // Steps that move on by themselves must reach a waiting step within MaxAutoSteps (this also refuses auto loops).
        foreach (var node in Nodes.Where(n => n.Kind is BotNodeKind.Message or BotNodeKind.Condition))
            if (AutoDepth(node.Id, 0) > MaxAutoSteps) errors.Add($"node '{node.Id}': moves on by itself more than {MaxAutoSteps} times (or loops)");
            else if (Emitted(node.Id) > MaxRenderedOutputs) errors.Add($"node '{node.Id}': sends more than {MaxRenderedOutputs} messages in one turn");
        return errors;
    }

    /// <summary>How many messages a step sends with the steps that follow it by themselves (call only on graphs without auto loops).</summary>
    private int Emitted(string id)
    {
        var node = Node(id)!;
        return node.Kind switch
        {
            BotNodeKind.Message => 1 + Emitted(node.Next!),
            BotNodeKind.Condition => (node.Branches ?? []).Select(b => b.Next).Append(node.Else!).Max(Emitted),
            _ => 1,
        };
    }

    private int AutoDepth(string id, int depth)
    {
        if (depth > MaxAutoSteps) return depth;
        var node = Node(id)!;
        return node.Kind switch
        {
            BotNodeKind.Message => AutoDepth(node.Next!, depth + 1),
            BotNodeKind.Condition => (node.Branches ?? []).Select(b => b.Next).Append(node.Else!).Max(n => AutoDepth(n, depth + 1)),
            _ => depth,
        };
    }

    private static IEnumerable<string> Edges(BotNode node)
    {
        if (node.Next is not null) yield return node.Next;
        if (node.Else is not null) yield return node.Else;
        if (node.Back is not null) yield return node.Back;
        foreach (var b in node.Branches ?? []) yield return b.Next;
        foreach (var o in node.Options ?? []) if (o.Action == BotCardAction.Goto && o.Target is not null) yield return o.Target;
    }

    private static bool ValidWhen(string when) =>
        when is "handoff:pending" or "handoff:none" || when.StartsWith("mode:", StringComparison.Ordinal) && ConnectionModeIds.All.Contains(when[5..]);

    /// <summary>A step's options as the card a bot sends (aliases stay on the server).</summary>
    public static (BotCardOutput Card, bool Valid) Card(BotNode node)
    {
        var card = new BotCardOutput(node.Text, (node.Options ?? []).Select(o => new BotCardOption(o.Id, o.Label, o.Action, o.Action == BotCardAction.Goto || o.Action == BotCardAction.Link ? o.Target : null)).ToList());
        return (card, BotCardPolicy.Valid(card));
    }
}
