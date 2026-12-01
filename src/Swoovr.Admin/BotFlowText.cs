using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Swoovr.Contracts;

namespace Swoovr.Admin;

/// <summary>
/// D509 (issue 767): wording and the form model for Admin → Bots → Conversation flows. The API checks and authorises everything;
/// this only turns the editor's form fields into a flow's JSON and back. Flow copy is always shown as plain text.
/// </summary>
public static class BotFlowText
{
    /// <summary>The step kinds an Admin can choose (Delegate is reserved and never publishes, so it isn't offered).</summary>
    public static readonly (string Id, string Label)[] Kinds =
    [
        ("choice", "Choice (a card of options)"), ("information", "Information (an answer with options)"), ("message", "Message (says it, then moves on)"),
        ("question", "Question (the member types)"), ("condition", "Condition (moves on by mode or handoff)"), ("escalation", "Escalation (offers a person)"), ("end", "End"),
    ];

    public static readonly (string Id, string Label)[] Actions =
    [
        ("goto", "Go to a step"), ("link", "Open a Swoovr screen"), ("back", "Back"), ("menu", "Main menu"), ("handoff-offer", "Ask the Swoovr team"),
        ("handoff-accept", "Yes, pass it on"), ("handoff-decline", "No thanks"), ("handoff-cancel", "Cancel the question"), ("restart", "Start again"), ("end", "End the chat"),
    ];

    /// <summary>D507: the screens a link option may open (BotLinks.All).</summary>
    public static readonly string[] Links = ["explore", "profile", "photos", "safety", "safety-advice", "report", "meeting-safety", "support", "connections", "travel", "community-guidelines"];

    public const int TranscriptMax = 24;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    public static string Status(string status) => status switch { "draft" => "Draft", "published" => "Published", "retired" => "Retired", _ => status };

    public static string Kind(string? kind) => Kinds.FirstOrDefault(k => k.Id == kind).Label ?? kind ?? "";

    public static string Action(string? action) => Actions.FirstOrDefault(a => a.Id == action).Label ?? action ?? "";

    /// <summary>"Dating bot (starter), Guide (assigned)", or "No bots".</summary>
    public static string UsedBy(IReadOnlyList<BotFlowUseView> uses) => uses.Count == 0 ? "No bots"
        : string.Join(", ", uses.Select(u => $"{u.DisplayName ?? "Unnamed bot"} in {BotText.Mode(u.ModeId)}{(u.Starter ? " (mode's starter)" : "")}"));

    public static string Refusal(int status, string? code) => (status, code) switch
    {
        (409, BotFlowCodes.RevisionConflict) => "Someone changed this draft since you opened it. This page now shows the latest saved draft; make your change again.",
        (400, BotFlowCodes.InvalidFlow) => "This draft has problems (listed below). Fix them, save, then try again.",
        (400, BotFlowCodes.InvalidFlowJson) => "That isn't a conversation flow's JSON. Nothing was saved.",
        (404, BotFlowCodes.NoDraft) => "This flow has no draft. Start one from a version below.",
        (409, BotFlowCodes.DraftExists) => "This flow already has a draft. Edit or discard it first.",
        (404, BotFlowCodes.UnknownFlow) => "That conversation flow doesn't exist.",
        (404, BotFlowCodes.UnknownVersion) => "That version doesn't exist.",
        (400, BotFlowCodes.FlowModeMismatch) => "Choose a flow written for this mode.",
        (409, BotFlowCodes.FlowNotPublished) => "Publish the flow before a bot uses it.",
        (409, "bot-mode-not-authorised") => "Authorise the bot in this mode first.",
        (400, BotFlowCodes.InvalidPreview) => "Type a message or choose an option to preview.",
        (400, "unknown-mode") => "Choose one of the four connection modes.",
        (400, "invalid-request") => "Give the flow a name of up to 80 characters.",
        (404, "not-a-bot") => "This account isn't an official bot.",
        _ => AdminText.Refusal(status, code),
    };

    public static BotFlowGraphDocument? Parse(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<BotFlowGraphDocument>(json, Json); }
        catch (JsonException) { return null; }
    }

    public static string Write(BotFlowGraphDocument graph) => JsonSerializer.Serialize(graph, Json);

    /// <summary>A comma-separated list ("first date, nervous") as a list, or null when empty.</summary>
    public static IReadOnlyList<string>? Words(string? text) =>
        text?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } words ? words : null;

    public static string Words(IReadOnlyList<string>? words) => words is null ? "" : string.Join(", ", words);

    /// <summary>A condition's branches, one per line as "mode:dating = dating-tips".</summary>
    public static IReadOnlyList<BotFlowBranchDocument>? Branches(string? text)
    {
        var lines = (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var branches = lines.Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries) is [var when, var next] ? new BotFlowBranchDocument(when, next) : new BotFlowBranchDocument(line, "")).ToList();
        return branches.Count > 0 ? branches : null;
    }

    public static string Branches(IReadOnlyList<BotFlowBranchDocument>? branches) =>
        branches is null ? "" : string.Join("\n", branches.Select(b => $"{b.When} = {b.Next}"));

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>A textarea's text with the browser's line endings made plain "\n".</summary>
    private static string Text(string? value) => (value ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    /// <summary>
    /// The editor form as a flow. Fields: entry, fallback, schema, count; per step n{i}.id, .kind, .text, .next, .back, .else,
    /// .keywords, .topic, .branches and .count; per option n{i}.o{j}.id, .label, .action, .target and .aliases.
    /// </summary>
    public static BotFlowGraphDocument Read(IFormCollection form)
    {
        string F(string name) => form[name].ToString();
        _ = int.TryParse(F("schema"), out var schema);
        _ = int.TryParse(F("count"), out var count);
        List<BotFlowNodeDocument> nodes = [];
        for (var i = 0; i < Math.Clamp(count, 0, 400); i++)
        {
            var p = $"n{i}.";
            _ = int.TryParse(F(p + "count"), out var optionCount);
            List<BotFlowOptionDocument> options = [];
            for (var j = 0; j < Math.Clamp(optionCount, 0, 40); j++)
            {
                var q = $"{p}o{j}.";
                options.Add(new BotFlowOptionDocument(F(q + "id").Trim(), Text(F(q + "label")), Optional(F(q + "action")) ?? "goto", Optional(F(q + "target")), Words(F(q + "aliases"))));
            }
            nodes.Add(new BotFlowNodeDocument(F(p + "id").Trim(), Optional(F(p + "kind")) ?? "choice", Text(F(p + "text")), options.Count > 0 ? options : null, Optional(F(p + "next")),
                Words(F(p + "keywords")), Optional(F(p + "back")), Branches(Text(F(p + "branches"))), Optional(F(p + "else")), Optional(F(p + "topic"))));
        }
        return new BotFlowGraphDocument(schema == 0 ? 1 : schema, F("entry").Trim(), F("fallback").Trim(), nodes);
    }

    /// <summary>
    /// A structural change from the editor's buttons: add-step, remove-step-{i}, up-{i}, down-{i}, add-option-{i},
    /// remove-option-{i}-{j}, option-up-{i}-{j}, option-down-{i}-{j}. Anything else leaves the flow as it is.
    /// </summary>
    public static BotFlowGraphDocument Apply(BotFlowGraphDocument graph, string op)
    {
        var nodes = (graph.Nodes ?? []).ToList();
        var parts = op.Split('-');
        int At(int index) => parts.Length > index && int.TryParse(parts[index], out var n) ? n : -1;
        static void Swap<T>(List<T> list, int a, int b) { if (a >= 0 && b >= 0 && a < list.Count && b < list.Count) (list[a], list[b]) = (list[b], list[a]); }
        List<BotFlowOptionDocument> Options(int i) => (nodes[i].Options ?? []).ToList();
        BotFlowGraphDocument With(int i, List<BotFlowOptionDocument> options) { nodes[i] = nodes[i] with { Options = options.Count > 0 ? options : null }; return graph with { Nodes = nodes }; }
        switch (parts)
        {
            case ["add", "step"]:
                var number = nodes.Count + 1;
                while (nodes.Any(n => n.Id == $"step-{number}")) number++;
                nodes.Add(new BotFlowNodeDocument($"step-{number}", "information", "", [new BotFlowOptionDocument("menu", "Main menu", "menu")]));
                return graph with { Nodes = nodes };
            case ["remove", "step", _] when At(2) is var i && i >= 0 && i < nodes.Count:
                nodes.RemoveAt(i); return graph with { Nodes = nodes };
            case ["up", _]: Swap(nodes, At(1), At(1) - 1); return graph with { Nodes = nodes };
            case ["down", _]: Swap(nodes, At(1), At(1) + 1); return graph with { Nodes = nodes };
            case ["add", "option", _] when At(2) is var i && i >= 0 && i < nodes.Count:
                var added = Options(i);
                var n2 = added.Count + 1;
                while (added.Any(o => o.Id == $"option-{n2}")) n2++;
                added.Add(new BotFlowOptionDocument($"option-{n2}", "", "goto"));
                return With(i, added);
            case ["remove", "option", _, _] when At(2) is var i && i >= 0 && i < nodes.Count:
                var left = Options(i);
                if (At(3) is var j && j >= 0 && j < left.Count) left.RemoveAt(j);
                return With(i, left);
            case ["option", "up", _, _] when At(2) is var i && i >= 0 && i < nodes.Count:
                var up = Options(i); Swap(up, At(3), At(3) - 1); return With(i, up);
            case ["option", "down", _, _] when At(2) is var i && i >= 0 && i < nodes.Count:
                var down = Options(i); Swap(down, At(3), At(3) + 1); return With(i, down);
            default: return graph;
        }
    }

    /// <summary>One line of the preview conversation: who said it, and for a bot's card its options.</summary>
    public sealed record PreviewLine(string Who, string Kind, string Text, IReadOnlyList<BotFlowPreviewOptionView>? Options = null);

    public static List<PreviewLine> ReadTranscript(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<PreviewLine>>(json, Json) ?? []; }
        catch (JsonException) { return []; }
    }

    public static string WriteTranscript(IReadOnlyList<PreviewLine> lines) =>
        JsonSerializer.Serialize(lines.TakeLast(TranscriptMax).ToList(), new JsonSerializerOptions(Json) { WriteIndented = false });

    public static string Outcome(string outcome) => outcome switch
    {
        "answered" => "Answered",
        "fallback" => "Fallback (the flow couldn't answer)",
        "handoff-offered" => "Offered a person",
        "handoff-requested" => "The member asked for a person (nothing is created in a preview)",
        _ => outcome,
    };
}
