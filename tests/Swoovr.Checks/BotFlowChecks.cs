using System.Text.RegularExpressions;
using Swoovr.Api.Bots;
using Swoovr.Domain;

/// <summary>
/// D508 (#766), pure logic.
///
/// The seeded starter flows for all four modes are valid and complete:
/// - each has four topics;
/// - each answer is real copy, with a next step where one exists, a way back, "something else" and the main menu;
/// - each has a fallback that offers a person;
/// - no flow says "AI" (D503) or contains placeholder text.
///
/// Validation refuses broken references, unreachable steps, loops that don't wait for the member, delegation and bad cards.
///
/// The engine:
/// - follows choices, back and the menu, and matches typed numbers, labels, aliases and topic keywords;
/// - gives the fallback for unknown or ambiguous text, never a guess;
/// - hides handoff options while handoff is off;
/// - moves to the newest version only at the menu, a restart or the end.
/// </summary>
static class BotFlowChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(string name, bool condition) { if (!condition) throw new Exception($"Bot flows: {name}"); count++; }

        var seeds = BotFlowSeeder.Seeds();
        Check("one seed per mode", seeds.Select(s => s.Mode).Order().SequenceEqual(ConnectionModeIds.All.Order()));
        foreach (var (mode, json) in seeds)
        {
            var graph = BotFlowGraph.Parse(json);
            Check($"{mode}: the seed parses", graph is not null);
            Check($"{mode}: the seed is valid ({string.Join("; ", graph!.Validate())})", graph.Validate().Count == 0);
            var menu = graph.Node(graph.Entry)!;
            var topics = menu.Options!.Where(o => o.Action == BotCardAction.Goto && o.Target != "other").Select(o => graph.Node(o.Target)!).ToList();
            Check($"{mode}: four topics plus something else", topics.Count == 4 && menu.Options!.Any(o => o.Target == "other"));
            foreach (var seedTopic in topics)
            {
                var answers = seedTopic.Options!.Where(o => o.Action == BotCardAction.Goto).Select(o => graph.Node(o.Target)!).ToList();
                Check($"{mode}/{seedTopic.Id}: has keywords and 2–3 answers", seedTopic.Keywords is { Count: > 2 } && answers.Count is >= 2 and <= 3);
                foreach (var seedAnswer in answers)
                {
                    var actions = seedAnswer.Options!.Select(o => o.Action).ToList();
                    Check($"{mode}/{seedAnswer.Id}: substantive copy", seedAnswer.Kind == BotNodeKind.Information && seedAnswer.Text.Length >= 120);
                    Check($"{mode}/{seedAnswer.Id}: back, something else and main menu", actions.Contains(BotCardAction.Back) && actions.Contains(BotCardAction.Menu)
                        && seedAnswer.Options!.Any(o => o.Target == "other"));
                }
                Check($"{mode}/{seedTopic.Id}: at least one answer has a next step in Swoovr", answers.Any(a => a.Options!.Any(o => o.Action == BotCardAction.Link)));
            }
            Check($"{mode}: the fallback offers a person, another question and the menu", graph.Node(graph.Fallback)!.Options!.Select(o => o.Action).ToHashSet()
                .SetEquals([BotCardAction.HandoffOffer, BotCardAction.Goto, BotCardAction.Menu]));
            Check($"{mode}: never says AI (D503)", !Regex.IsMatch(json, @"\bAI\b"));
            Check($"{mode}: no placeholder text", !Regex.IsMatch(json, "(?i)lorem|todo|tbd|placeholder|xxx"));
            Check($"{mode}: no claims of having acted", !Regex.IsMatch(json, "(?i)i('ve| have) (booked|found you|contacted|matched)"));
        }

        // Validation.
        BotNode Choice(string id, string text, params BotNodeOption[] options) => new(id, BotNodeKind.Choice, text, options);
        BotNodeOption Go(string id, string target) => new(id, "Go " + id, BotCardAction.Goto, target);
        var menuOption = new BotNodeOption("menu", "Main menu", BotCardAction.Menu);
        var good = new BotFlowGraph(1, "menu", "fallback", [
            Choice("menu", "Pick one.", Go("a", "a"), Go("b", "b")),
            new("a", BotNodeKind.Information, "Answer A.", [menuOption, new("back", "Back", BotCardAction.Back)], Back: "menu", Keywords: ["alpha"], Topic: "a"),
            new("b", BotNodeKind.Message, "Hello from B.", Next: "c"),
            new("c", BotNodeKind.Condition, "", Branches: [new("mode:business", "a")], Else: "menu"),
            new("fallback", BotNodeKind.Information, "Can't help.", [menuOption, new("ask", "Ask the team", BotCardAction.HandoffOffer)]),
            new("esc", BotNodeKind.Escalation, "Share it?", [new("yes", "Yes", BotCardAction.HandoffAccept), new("no", "No", BotCardAction.HandoffDecline)]),
        ]);
        Check("a small valid graph is valid (" + string.Join("; ", good.Validate()) + ")", good.Validate().Count == 0);
        var reachable = good;
        Check("a step reached only by its keywords is reachable (PR 786)", (good with { Nodes = [.. good.Nodes, new("typed", BotNodeKind.Information, "Typed answer.", [menuOption], Keywords: ["typed topic"])] }).Validate().Count == 0);
        Check("an unreachable step is refused", (good with { Nodes = [.. good.Nodes, new("lost", BotNodeKind.End, "Bye.")] }).Validate().Any(e => e.Contains("'lost': unreachable")));
        Check("offering a person needs an escalation step", (good with { Nodes = [.. good.Nodes.Where(n => n.Id != "esc")] }).Validate().Any(e => e.Contains("no escalation step")));
        Check("a missing goto target is refused", (reachable with { Nodes = [.. reachable.Nodes.Select(n => n.Id == "menu" ? Choice("menu", "Pick.", Go("a", "nowhere")) : n)] })
            .Validate().Any(e => e.Contains("missing step")));
        Check("a missing entry is refused", (reachable with { Entry = "start" }).Validate().Contains("entry: missing"));
        Check("a missing fallback is refused", (reachable with { Fallback = "gone" }).Validate().Contains("fallback: missing"));
        Check("duplicate ids are refused", (reachable with { Nodes = [.. reachable.Nodes, new("a", BotNodeKind.End, "Bye.")] }).Validate().Any(e => e.Contains("duplicate")));
        var loop = reachable with { Nodes = [.. reachable.Nodes.Select(n => n.Id == "b" ? n with { Next = "b2" } : n), new("b2", BotNodeKind.Message, "Again.", Next: "b")] };
        Check("a loop that never waits for the member is refused", loop.Validate().Any(e => e.Contains("moves on by itself")));
        var delegated = reachable with { Nodes = [.. reachable.Nodes.Select(n => n.Id == "a" ? n with { Kind = BotNodeKind.Delegate } : n)] };
        Check("delegation to another provider is refused (#770)", delegated.Validate().Any(e => e.Contains("delegation")));
        var noWayBack = reachable with { Nodes = [.. reachable.Nodes.Select(n => n.Id == "a" ? n with { Options = [Go("x", "menu")] } : n)] };
        Check("an answer without back or menu is refused", noWayBack.Validate().Any(e => e.Contains("back or main menu")));
        var badLink = reachable with { Nodes = [.. reachable.Nodes.Select(n => n.Id == "a" ? n with { Options = [menuOption, new("web", "Web", BotCardAction.Link, "https://example.test")] } : n)] };
        Check("a link outside Swoovr is refused", badLink.Validate().Any(e => e.Contains("valid card")));
        Check("an unknown condition is refused", (reachable with { Nodes = [.. reachable.Nodes.Select(n => n.Id == "c" ? n with { Branches = [new("account:verified", "a")] } : n)] })
            .Validate().Any(e => e.Contains("unknown condition")));
        Check("bad JSON reads as nothing", BotFlowGraph.Parse("{not json") is null);

        // The engine, on the Dating seed.
        var dating = BotFlowGraph.Parse(seeds.Single(s => s.Mode == ConnectionModeIds.Dating).Json)!;
        var v1 = new BotFlowRef(Guid.NewGuid(), dating);
        var v2 = new BotFlowRef(Guid.NewGuid(), dating);
        BotTurnContext Ctx(string? node, BotTurnInput input, IReadOnlyList<BotCardOption>? open = null) =>
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), ConnectionModeIds.Dating, v1.VersionId, node, input, open);
        BotTurnInput Text(string t) => new(BotInputKind.Text, t);
        BotTurnInput Pick(string id) => new(BotInputKind.Choice, null, id);
        BotCardOutput? CardOf(BotFlowStep s) => s.Outputs.OfType<BotCardOutput>().LastOrDefault();

        var hello = BotFlowEngine.Run(Ctx(null, Text("Hi!")), null, v1);
        Check("a first hello gets the lead line and the menu", hello.Outputs[0] is BotTextOutput { Text: BotCopy.MenuLead } && CardOf(hello)?.Prompt == dating.Node("menu")!.Text
            && hello.NodeId == "menu" && hello.Outcome == BotOutcomes.Answered);
        var topic = BotFlowEngine.Run(Ctx("menu", Pick("icebreakers")), v1, v1);
        Check("a choice goes to its topic", topic.NodeId == "icebreakers" && topic.Topic == "icebreakers" && CardOf(topic)!.Options.Count == 4);
        var answer = BotFlowEngine.Run(Ctx("icebreakers", Pick("first-message")), v1, v1);
        Check("an answer is the authored text with its options", CardOf(answer)!.Prompt == dating.Node("first-message")!.Text && answer.NodeId == "first-message");
        Check("back returns to the topic", BotFlowEngine.Run(Ctx("first-message", Pick("back")), v1, v2) is { NodeId: "icebreakers" } back && back.VersionId == v1.VersionId);
        var topicBackToMenu = new BotFlowRef(v1.VersionId, dating with { Nodes = [.. dating.Nodes.Select(n => n.Id == "icebreakers" ? n with { Options = [.. n.Options!, new BotNodeOption("back", "Back", BotCardAction.Back)] } : n)] });
        Check("a back option that returns to the main menu moves to the newest version (PR 786)", BotFlowEngine.Run(Ctx("icebreakers", Pick("back")), topicBackToMenu, v2) is { NodeId: "menu" } backed
            && backed.VersionId == v2.VersionId);
        Check("the main menu moves to the newest version", BotFlowEngine.Run(Ctx("first-message", Pick("menu")), v1, v2) is { NodeId: "menu" } m && m.VersionId == v2.VersionId);
        var open = CardOf(topic)!.Options;
        Check("typing a number picks from the open card", BotFlowEngine.Run(Ctx("icebreakers", Text("2"), open), v1, v1).NodeId == "keep-going");
        Check("typing back goes back", BotFlowEngine.Run(Ctx("first-message", Text("Back")), v1, v1).NodeId == "icebreakers");
        Check("typing a label picks from the open card", BotFlowEngine.Run(Ctx("icebreakers", Text("main menu"), open), v1, v1).NodeId == "menu");
        Check("a topic keyword reaches its topic from anywhere", BotFlowEngine.Run(Ctx("first-message", Text("any tips for a first date?")), v1, v1).NodeId == "safety");
        Check("a keyword reaches its topic in a brand-new chat", BotFlowEngine.Run(Ctx(null, Text("help with my bio")), null, v1).NodeId == "profile");
        var unknown = BotFlowEngine.Run(Ctx("menu", Text("what's the capital of Peru")), v1, v1);
        Check("unknown text gets the fallback, never a guess", unknown.NodeId == "fallback" && unknown.Outcome == BotOutcomes.Fallback
            && CardOf(unknown)!.Options.Any(o => o.Action == BotCardAction.HandoffOffer));
        Check("ambiguous text gets the fallback", BotFlowEngine.Run(Ctx("menu", Text("profile meeting")), v1, v1).NodeId == "fallback");
        // PR 787 review: a fallback that is the escalation step offers consent at once, and still marks the text as unanswered;
        // asking for a person from a menu is an offer but not an unanswered question.
        var escalationFallback = new BotFlowRef(Guid.NewGuid(), dating with { Fallback = "escalation" });
        Check("PR 787 an escalation fallback offers consent and remembers the text as unanswered",
            BotFlowEngine.Run(Ctx("menu", Text("what's the capital of Peru")), escalationFallback, escalationFallback) is { Outcome: BotOutcomes.HandoffOffered, Unanswered: true, NodeId: "escalation" }
            && unknown.Unanswered && !BotFlowEngine.Run(Ctx("fallback", Pick("ask-team")), v1, v1).Unanswered);
        var off = BotFlowEngine.Run(Ctx("menu", Text("what's the capital of Peru")), v1, v1, handoffAvailable: false);
        Check("handoff off: the fallback hides the person option", CardOf(off)!.Options.All(o => o.Action != BotCardAction.HandoffOffer));
        var offer = BotFlowEngine.Run(Ctx("fallback", Pick("ask-team")), v1, v1);
        Check("asking for a person offers the handoff and says what is shared", offer.NodeId == "escalation" && offer.Outcome == BotOutcomes.HandoffOffered
            && CardOf(offer)!.Prompt.Contains("only that question"));
        var consentCard = CardOf(offer)!.Options;
        Check("PR 787 a question mentioning yes is not consent", BotFlowEngine.Run(Ctx("escalation", Text("What happens if I say yes?"), consentCard), v1, v1) is { HandoffRequested: false });
        Check("PR 787 an explicit yes is consent", BotFlowEngine.Run(Ctx("escalation", Text("Yes"), consentCard), v1, v1) is { HandoffRequested: true }
            && BotFlowEngine.Run(Ctx("escalation", Text("1"), consentCard), v1, v1) is { HandoffRequested: true });
        Check("accepting requests the handoff", BotFlowEngine.Run(Ctx("escalation", Pick("share")), v1, v1) is { HandoffRequested: true, Outcome: BotOutcomes.HandoffRequested });
        Check("declining shares nothing and shows the menu", BotFlowEngine.Run(Ctx("escalation", Pick("decline")), v1, v1)
            is { HandoffRequested: false, NodeId: "menu" } declined && declined.Outputs[0] is BotTextOutput { Text: BotCopy.HandoffDeclined });
        Check("handoff off: asking says so and shows the menu", BotFlowEngine.Run(Ctx("fallback", Pick("ask-team")), v1, v1, handoffAvailable: false)
            is { NodeId: "menu" } unavailable && unavailable.Outputs[0] is BotTextOutput { Text: BotCopy.HandoffUnavailable });
        var photo = BotFlowEngine.Run(Ctx("icebreakers", new BotTurnInput(BotInputKind.Media, null)), v1, v1);
        Check("a photo gets the can't-read line and the same card again", photo.Outputs[0] is BotTextOutput { Text: BotCopy.CantRead } && photo.NodeId == "icebreakers");
        Check("menu at any time", BotFlowEngine.Run(Ctx("first-message", Text("menu")), v1, v2) is { NodeId: "menu" } again && again.Outputs.Count == 1);
        Check("an option from another step is never followed", BotFlowEngine.Run(Ctx("menu", Pick("first-message")), v1, v2).NodeId == "menu");
        Check("a pinned step that no longer exists starts at the menu", BotFlowEngine.Run(Ctx("gone", Text("hello")), v1, v2) is { NodeId: "menu" } restart && restart.VersionId == v2.VersionId);
        var small = new BotFlowRef(Guid.NewGuid(), reachable);
        Check("a condition follows the chat's mode", BotFlowEngine.Run(Ctx("menu", Pick("b")) with { ModeId = ConnectionModeIds.Business }, small, small).NodeId == "a"
            && BotFlowEngine.Run(Ctx("menu", Pick("b")), small, small) is { NodeId: "menu" } elsewise && elsewise.Outputs[0] is BotTextOutput { Text: "Hello from B." });
        // PR 786 review: the welcome's menu hides handoff options unless the caller says handoff can complete.
        var menuWithPerson = new BotFlowRef(Guid.NewGuid(), reachable with { Nodes = [.. reachable.Nodes.Select(n => n.Id == "menu" ? n with { Options = [.. n.Options!, new BotNodeOption("ask", "Ask the team", BotCardAction.HandoffOffer)] } : n)] });
        Check("the welcome menu hides handoff by default", BotFlowEngine.Menu(menuWithPerson, null).Outputs.OfType<BotCardOutput>().Single().Options.All(o => o.Action != BotCardAction.HandoffOffer)
            && BotFlowEngine.Menu(menuWithPerson, null, handoffAvailable: true).Outputs.OfType<BotCardOutput>().Single().Options.Any(o => o.Action == BotCardAction.HandoffOffer));
        // PR 784 review: the longest rendering validation allows (five messages and a card) plus a fixed line still fits the responder.
        var chain = new BotFlowGraph(1, "menu", "fallback", [
            Choice("menu", "Pick.", Go("go", "m1")),
            new("m1", BotNodeKind.Message, "One.", Next: "m2"), new("m2", BotNodeKind.Message, "Two.", Next: "m3"), new("m3", BotNodeKind.Message, "Three.", Next: "m4"),
            new("m4", BotNodeKind.Message, "Four.", Next: "m5"), new("m5", BotNodeKind.Message, "Five.", Next: "menu"),
            new("fallback", BotNodeKind.Information, "Can't help.", [menuOption]),
        ]);
        Check("five messages and a card are within the limits", chain.Validate().Count == 0);
        var longest = new BotFlowRef(Guid.NewGuid(), chain);
        var rendered = BotFlowEngine.Run(Ctx("menu", Pick("go")), longest, longest);
        Check("the longest rendering is a sendable answer", rendered.Outputs.Count == BotFlowGraph.MaxRenderedOutputs && BotTurnPolicy.Acceptable(new BotTurnResult(rendered.Outputs, rendered.Outcome)));
        Check("a fixed line before it still fits", BotTurnPolicy.Acceptable(new BotTurnResult([new BotTextOutput(BotCopy.CantRead), .. rendered.Outputs, new BotTextOutput(BotCopy.HandoffUnavailable)], BotOutcomes.Answered)));
        foreach (var (mode, json) in seeds)
            Check($"{mode}: every answer the engine gives is a card a bot may send", BotTurnPolicy.Acceptable(new BotTurnResult(
                BotFlowEngine.Menu(new BotFlowRef(Guid.NewGuid(), BotFlowGraph.Parse(json)!), mode).Outputs, BotOutcomes.Answered)));
        Console.WriteLine($"PASS: bot flows ({count} checks).");
    }
}
