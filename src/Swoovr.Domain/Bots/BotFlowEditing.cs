using System.Text.Json;

namespace Swoovr.Domain;

/// <summary>Why a draft's JSON can't even be saved (D509). An invalid flow can be saved; only these refuse it.</summary>
public enum BotFlowShapeError { None, TooLarge, NotJson, Shape }

/// <summary>
/// D509 (#767, DEFAULT): the Admin flow editor's rules, pure.
/// - A draft may be saved while it is still invalid (an Admin builds it up step by step); only JSON that is too large or not a
///   flow at all is refused (<see cref="Read"/>). <see cref="BotFlowGraph.Validate"/> decides whether it can be published.
/// - A new flow starts from <see cref="Starter"/>, the smallest graph that validates, or a copy of another flow's published graph.
/// - Preview runs <see cref="BotFlowEngine"/> on a graph in memory and never writes anything (<see cref="Preview"/>).
/// </summary>
public static class BotFlowEditing
{
    /// <summary>The largest draft JSON accepted (characters): 200 steps of full text with options fit well inside it.</summary>
    public const int JsonMax = 512 * 1024, NameMax = 80, KeyMax = 64, KeyPrefixMax = 40;
    public const string StarterPrefix = "starter-";

    /// <summary>
    /// Reads a draft's JSON for saving. It must be a flow's shape (an object with a nodes list; each step with an id; options,
    /// keywords, aliases and branches without empty entries), but it need not be valid. A step's missing text reads as empty.
    /// </summary>
    public static (BotFlowGraph? Graph, BotFlowShapeError Error) Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return (null, BotFlowShapeError.NotJson);
        if (json.Length > JsonMax) return (null, BotFlowShapeError.TooLarge);
        BotFlowGraph? graph;
        try { graph = JsonSerializer.Deserialize<BotFlowGraph>(json, BotFlowGraph.Json); }
        catch (JsonException) { return (null, BotFlowShapeError.NotJson); }
        catch (NotSupportedException) { return (null, BotFlowShapeError.NotJson); }
        if (graph?.Nodes is null || graph.Nodes.Count > BotFlowGraph.MaxNodes * 2) return (null, BotFlowShapeError.Shape);
        List<BotNode> nodes = [];
        foreach (var node in graph.Nodes)
        {
            if (node?.Id is null) return (null, BotFlowShapeError.Shape);
            if (node.Options is { } options && options.Any(o => o?.Id is null || o.Label is null || (o.Aliases?.Any(a => a is null) ?? false))) return (null, BotFlowShapeError.Shape);
            if (node.Keywords?.Any(k => k is null) == true || node.Branches?.Any(b => b?.When is null || b.Next is null) == true) return (null, BotFlowShapeError.Shape);
            nodes.Add(node.Text is null ? node with { Text = "" } : node);
        }
        return (graph with { Entry = graph.Entry ?? "", Fallback = graph.Fallback ?? "", Nodes = nodes }, BotFlowShapeError.None);
    }

    /// <summary>The smallest flow that publishes: a main menu with one answer, and a fallback that offers the menu.</summary>
    public static BotFlowGraph Starter() => new(BotFlowGraph.CurrentSchema, "menu", "fallback",
    [
        new BotNode("menu", BotNodeKind.Choice, "Hi! Pick a topic and I'll point you in the right direction.",
            [new BotNodeOption("answer", "A first topic", BotCardAction.Goto, "answer")], Topic: "menu"),
        new BotNode("answer", BotNodeKind.Information, "Write the answer for this topic here.",
            [new BotNodeOption("menu", "Main menu", BotCardAction.Menu)], Topic: "answer"),
        new BotNode("fallback", BotNodeKind.Information, "Sorry, I can't answer that one. Here's what I can help with.",
            [new BotNodeOption("menu", "Main menu", BotCardAction.Menu)], Topic: "fallback"),
    ]);

    /// <summary>A flow's name: 1–80 characters of clean single-line text.</summary>
    public static string? CleanName(string? name)
    {
        var clean = MessagingPolicy.CleanText(name);
        return clean is null || clean.Length > NameMax || clean.Contains('\n') || clean.Contains('\r') || clean.Contains('\t') ? null : clean;
    }

    /// <summary>
    /// A new flow's key: its mode and a short random part ("friends-3f9a1c2b"). "starter-" keys belong to the seed (D508), so an
    /// Admin's flow never takes one.
    /// </summary>
    public static string NewKey(string mode, Guid id) => mode + "-" + id.ToString("N")[..8];

    public static bool SeedKey(string key) => key.StartsWith(StarterPrefix, StringComparison.Ordinal);

    /// <summary>
    /// The member input a preview turn sends: "start" (show the entry, or a chosen step), "text" (typed) or "choice" (an option of
    /// the step's card). Null when the input doesn't make sense (a choice with no option id, or text that isn't clean).
    /// </summary>
    public static BotTurnInput? PreviewInput(string? kind, string? text, string? optionId) => kind switch
    {
        "text" when MessagingPolicy.CleanText(text) is { } clean => new BotTurnInput(BotInputKind.Text, clean),
        "choice" when BotCardPolicy.ValidId(optionId) => new BotTurnInput(BotInputKind.Choice, null, optionId),
        "media" => new BotTurnInput(BotInputKind.Media, null),
        _ => null,
    };

    /// <summary>
    /// One preview turn on a graph held in memory: the same engine the live bots use, with the graph standing in for both the
    /// pinned and the newest version. "start" shows a step (the entry when none is given). Writes nothing anywhere.
    /// </summary>
    public static BotFlowStep? Preview(BotFlowGraph graph, string? mode, string kind, string? nodeId, string? text, string? optionId, bool handoffAvailable)
    {
        var flow = new BotFlowRef(Guid.Empty, graph);
        if (kind == "start") return BotFlowEngine.Show(flow, nodeId is null || graph.Node(nodeId) is null ? graph.Entry : nodeId, mode, handoffAvailable);
        if (PreviewInput(kind, text, optionId) is not { } input) return null;
        // The card the member is looking at, as the chat showed it (without handoff options while handoff is off).
        var openCard = graph.Node(nodeId) is { Options.Count: > 0 } node
            ? BotFlowGraph.Card(node).Card.Options.Where(o => handoffAvailable || o.Action is not (BotCardAction.HandoffOffer or BotCardAction.HandoffAccept)).ToList() : null;
        var context = new BotTurnContext(Guid.Empty, Guid.Empty, Guid.Empty, mode, Guid.Empty, nodeId, input, openCard);
        return BotFlowEngine.Run(context, flow, flow, handoffPending: false, handoffAvailable);
    }
}
