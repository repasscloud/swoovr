extern alias AdminHost;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Swoovr.Api.Bots;
using Swoovr.Contracts;
using Swoovr.Domain;
using BotFlowText = AdminHost::Swoovr.Admin.BotFlowText;

/// <summary>
/// D509 (#767), pure logic.
///
/// Saving a draft:
/// - accepts an invalid flow (an Admin builds it up), but refuses JSON that is too large or isn't a flow's shape;
/// - a step's missing text reads as empty, never as a crash in validation.
///
/// New flows start from the smallest valid flow; their keys never take the seed's "starter-" prefix.
///
/// Preview runs the live engine on a graph in memory: start at the entry or any step, choose options, type text, send a photo.
///
/// The Admin form turns into the same JSON the API stores, and add/remove/move change only what they name.
///
/// Flow routes aren't in the sensitive-access log: flows are Swoovr's own copy, not member records (their changes are audited).
/// </summary>
static class BotFlowEditorChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(string name, bool condition) { if (!condition) throw new Exception($"Bot flow editor: {name}"); count++; }

        // Saving: shape only.
        var starter = BotFlowEditing.Starter();
        Check("the starter flow is valid", starter.Validate().Count == 0);
        Check("the starter round-trips through the save reader", BotFlowEditing.Read(starter.Write()) is ({ } read, BotFlowShapeError.None) && read.Write() == starter.Write());
        var broken = starter with { Entry = "nowhere", Nodes = [.. starter.Nodes, new BotNode("loose", BotNodeKind.Information, "")] };
        Check("an invalid flow can still be saved", BotFlowEditing.Read(broken.Write()) is ({ } invalid, BotFlowShapeError.None) && invalid.Validate().Count > 0);
        Check("empty or non-JSON text is refused", BotFlowEditing.Read("").Error == BotFlowShapeError.NotJson && BotFlowEditing.Read("{not json").Error == BotFlowShapeError.NotJson);
        Check("an unknown step kind is refused", BotFlowEditing.Read("""{"schema":1,"entry":"a","fallback":"a","nodes":[{"id":"a","kind":"canvas","text":"x"}]}""").Error == BotFlowShapeError.NotJson);
        Check("JSON without nodes is refused", BotFlowEditing.Read("""{"schema":1,"entry":"a"}""").Error == BotFlowShapeError.Shape
            && BotFlowEditing.Read("[]").Error != BotFlowShapeError.None);
        Check("a step without an id is refused", BotFlowEditing.Read("""{"schema":1,"nodes":[{"kind":"end","text":"Bye"}]}""").Error == BotFlowShapeError.Shape);
        Check("an option without a label is refused", BotFlowEditing.Read("""{"schema":1,"nodes":[{"id":"a","kind":"choice","text":"x","options":[{"id":"o","action":"menu"}]}]}""").Error == BotFlowShapeError.Shape);
        Check("a null keyword is refused", BotFlowEditing.Read("""{"schema":1,"nodes":[{"id":"a","kind":"end","text":"x","keywords":[null]}]}""").Error == BotFlowShapeError.Shape);
        Check("JSON over the size limit is refused", BotFlowEditing.Read("{\"schema\":1,\"nodes\":[],\"pad\":\"" + new string('x', BotFlowEditing.JsonMax) + "\"}").Error == BotFlowShapeError.TooLarge);
        var textless = BotFlowEditing.Read("""{"schema":1,"entry":"a","fallback":"a","nodes":[{"id":"a","kind":"choice"}]}""");
        Check("a missing text reads as empty and validates without crashing", textless.Graph is { } t && t.Nodes[0].Text == "" && t.Validate().Any(e => e.Contains("text")));
        foreach (var (mode, json) in BotFlowSeeder.Seeds())
            Check($"{mode}: the seed reads for editing unchanged", BotFlowEditing.Read(json) is ({ } seed, BotFlowShapeError.None) && seed.Write() == BotFlowGraph.Parse(json)!.Write());

        // Names and keys.
        Check("a name is 1–80 characters of one line", BotFlowEditing.CleanName("  Dating help  ") == "Dating help" && BotFlowEditing.CleanName("") is null
            && BotFlowEditing.CleanName(new string('n', 81)) is null && BotFlowEditing.CleanName("Two\nlines") is null);
        var key = BotFlowEditing.NewKey(ConnectionModeIds.Friends, Guid.NewGuid());
        Check("a new key is the mode and a short id, never a seed key", key.StartsWith("friends-") && key.Length == 16 && !BotFlowEditing.SeedKey(key)
            && BotFlowEditing.SeedKey(BotFlowStore.StarterKey(ConnectionModeIds.Friends)));

        // Preview: the live engine, in memory.
        var dating = BotFlowGraph.Parse(BotFlowSeeder.Seeds().Single(s => s.Mode == ConnectionModeIds.Dating).Json)!;
        var start = BotFlowEditing.Preview(dating, ConnectionModeIds.Dating, "start", null, null, null, true)!;
        Check("start shows the main menu card", start is { NodeId: "menu", Outputs: [BotCardOutput card] } && card.Prompt == dating.Node("menu")!.Text);
        var chosen = BotFlowEditing.Preview(dating, ConnectionModeIds.Dating, "choice", "menu", null, "icebreakers", true)!;
        Check("choosing an option follows it", chosen.NodeId == "icebreakers");
        var typed = BotFlowEditing.Preview(dating, ConnectionModeIds.Dating, "text", "menu", "1", null, true)!;
        Check("a typed number picks the card's option", typed.NodeId == dating.Node("menu")!.Options![0].Target);
        Check("a keyword reaches its topic", BotFlowEditing.Preview(dating, ConnectionModeIds.Dating, "text", null, "Any tips on a first message?", null, true)!.NodeId == "icebreakers");
        Check("unknown text gets the fallback", BotFlowEditing.Preview(dating, ConnectionModeIds.Dating, "text", "menu", "What's the capital of Peru?", null, true)!.Outcome == BotOutcomes.Fallback);
        Check("a photo gets the can't-read line", BotFlowEditing.Preview(dating, ConnectionModeIds.Dating, "media", "menu", null, null, true)!.Outputs[0] is BotTextOutput { Text: BotCopy.CantRead });
        Check("start can begin at any step", BotFlowEditing.Preview(dating, ConnectionModeIds.Dating, "start", "icebreakers", null, null, true)!.NodeId == "icebreakers");
        Check("handoff options are hidden while handoff is off", BotFlowEditing.Preview(dating, ConnectionModeIds.Dating, "text", "menu", "What's the capital of Peru?", null, false)!
            .Outputs.OfType<BotCardOutput>().All(c => c.Options.All(o => o.Action is not (BotCardAction.HandoffOffer or BotCardAction.HandoffAccept))));
        Check("an empty message or a forged option id is not a turn", BotFlowEditing.Preview(dating, null, "text", "menu", "   ", null, true) is null
            && BotFlowEditing.Preview(dating, null, "choice", "menu", null, "../menu", true) is null && BotFlowEditing.Preview(dating, null, "delete", null, null, null, true) is null);

        // The Admin form: fields → the API's JSON, and structural buttons.
        var form = new FormCollection(new Dictionary<string, StringValues>
        {
            ["schema"] = "1", ["entry"] = "menu", ["fallback"] = "fallback", ["count"] = "2",
            ["n0.id"] = "menu", ["n0.kind"] = "choice", ["n0.text"] = "Pick one.\r\nAny one.", ["n0.topic"] = "menu", ["n0.count"] = "1",
            ["n0.o0.id"] = "faq", ["n0.o0.label"] = "Questions", ["n0.o0.action"] = "goto", ["n0.o0.target"] = "fallback", ["n0.o0.aliases"] = "faq, help me",
            ["n1.id"] = "fallback", ["n1.kind"] = "information", ["n1.text"] = "Sorry.", ["n1.keywords"] = "", ["n1.count"] = "1",
            ["n1.o0.id"] = "menu", ["n1.o0.label"] = "Main menu", ["n1.o0.action"] = "menu", ["n1.o0.target"] = "",
        });
        var doc = BotFlowText.Read(form);
        var api = BotFlowEditing.Read(BotFlowText.Write(doc));
        Check("the form becomes a flow the API reads", api is ({ } fromForm, BotFlowShapeError.None) && fromForm.Validate().Count == 0
            && fromForm.Node("menu")!.Text == "Pick one.\nAny one." && fromForm.Node("menu")!.Options![0].Aliases!.SequenceEqual(["faq", "help me"])
            && fromForm.Node("fallback")!.Options![0] is { Action: BotCardAction.Menu, Target: null } && fromForm.Node("fallback")!.Keywords is null);
        Check("a flow's JSON reads back into the same form model", BotFlowText.Write(BotFlowText.Parse(api.Graph!.Write())!) == BotFlowText.Write(BotFlowText.Parse(BotFlowText.Write(doc))!));
        var added = BotFlowText.Apply(doc, "add-step");
        Check("add step appends a new step with a unique id", added.Nodes!.Count == 3 && added.Nodes[2].Id == "step-3");
        Check("move down swaps two steps", BotFlowText.Apply(doc, "down-0").Nodes!.Select(n => n.Id).SequenceEqual(["fallback", "menu"]));
        Check("move up at the top changes nothing", BotFlowText.Apply(doc, "up-0").Nodes!.Select(n => n.Id).SequenceEqual(["menu", "fallback"]));
        Check("remove step removes only that step", BotFlowText.Apply(doc, "remove-step-1").Nodes!.Select(n => n.Id).SequenceEqual(["menu"]));
        var withOption = BotFlowText.Apply(doc, "add-option-0");
        Check("add option appends an option", withOption.Nodes![0].Options!.Select(o => o.Id).SequenceEqual(["faq", "option-2"]));
        Check("option up and down reorder options", BotFlowText.Apply(withOption, "option-up-0-1").Nodes![0].Options!.Select(o => o.Id).SequenceEqual(["option-2", "faq"])
            && BotFlowText.Apply(withOption, "option-down-0-1").Nodes![0].Options!.Select(o => o.Id).SequenceEqual(["faq", "option-2"]));
        Check("remove option removes it", BotFlowText.Apply(doc, "remove-option-0-0").Nodes![0].Options is null);
        Check("an unknown or out-of-range button changes nothing", BotFlowText.Write(BotFlowText.Apply(doc, "remove-step-9")) == BotFlowText.Write(doc)
            && BotFlowText.Write(BotFlowText.Apply(doc, "save")) == BotFlowText.Write(doc));
        Check("a condition's branches read one per line", BotFlowText.Branches("mode:dating = tips\nhandoff:pending=waiting") is [{ When: "mode:dating", Next: "tips" }, { When: "handoff:pending", Next: "waiting" }]
            && BotFlowText.Branches(BotFlowText.Branches("mode:dating = tips")) == "mode:dating = tips");
        Check("a preview transcript is capped", BotFlowText.ReadTranscript(BotFlowText.WriteTranscript(Enumerable.Range(0, 40).Select(i => new BotFlowText.PreviewLine("bot", "text", "Line " + i)).ToList()))
            is { Count: BotFlowText.TranscriptMax } capped && capped[^1].Text == "Line 39");
        Check("a forged transcript reads as empty", BotFlowText.ReadTranscript("<script>") is []);
        Check("revision conflicts get their own wording", BotFlowText.Refusal(409, BotFlowCodes.RevisionConflict).Contains("Someone changed this draft"));

        // Not in the sensitive-access log (flows are staff-authored copy; changes are audited instead).
        var id = Guid.NewGuid();
        foreach (var (method, path) in new[] { ("GET", "/api/admin/bot-flows"), ("GET", $"/api/admin/bot-flows/{id}"), ("PUT", $"/api/admin/bot-flows/{id}/draft"),
                     ("POST", $"/api/admin/bot-flows/{id}/draft/preview"), ("PUT", $"/api/admin/accounts/{id}/bot-flow-assignments") })
            Check($"{method} {path} isn't a sensitive-access route", StaffAccessPolicy.Classify(method, path, 200) is null);
        Console.WriteLine($"PASS: bot flow editor ({count} checks).");
    }
}
