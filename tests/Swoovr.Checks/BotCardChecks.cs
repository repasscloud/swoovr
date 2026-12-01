using Swoovr.Client;
using Swoovr.Domain;

/// <summary>
/// D507 (#765), pure logic. Covers:
/// - card limits (ids, labels, prompt, option count);
/// - targets only where an action needs one, and links only to known screens;
/// - the plain-text version, and typed numbers and labels;
/// - stale, unknown and link choices refused;
/// - the web's link routes.
/// </summary>
static class BotCardChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(string name, bool condition) { if (!condition) throw new Exception($"Bot cards: {name}"); count++; }

        BotCardOption Go(string id, string label, string target = "next") => new(id, label, BotCardAction.Goto, target);
        var ok = new BotCardOutput("What would you like help with?", [Go("icebreakers", "Icebreakers"), new("explore", "Explore Dating", BotCardAction.Link, BotLinks.Explore),
            new("menu", "Main menu", BotCardAction.Menu), new("person", "Ask the Swoovr team", BotCardAction.HandoffOffer)]);
        Check("a well-formed card is valid", BotCardPolicy.Valid(ok));
        Check("no options is refused", !BotCardPolicy.Valid(ok with { Options = [] }));
        Check("more than eight options are refused", !BotCardPolicy.Valid(ok with { Options = Enumerable.Range(1, 9).Select(i => Go("o" + i, "Option " + i)).ToList() }));
        Check("duplicate ids are refused", !BotCardPolicy.Valid(ok with { Options = [Go("a", "One"), Go("a", "Two")] }));
        foreach (var bad in new[] { "", "Upper", "has space", "-lead", "a/b", "../x", new string('a', 33) })
            Check($"option id '{bad}' is refused", !BotCardPolicy.Valid(ok with { Options = [Go(bad, "Label")] }));
        Check("a label over 60 characters is refused", !BotCardPolicy.Valid(ok with { Options = [Go("a", new string('x', 61))] }));
        Check("a label on two lines is refused", !BotCardPolicy.Valid(ok with { Options = [Go("a", "Two\nlines")] }));
        Check("a prompt over 600 characters is refused", !BotCardPolicy.Valid(ok with { Prompt = new string('x', 601) }));
        Check("an untrimmed prompt is refused", !BotCardPolicy.Valid(ok with { Prompt = " padded" }));
        Check("goto needs a step", !BotCardPolicy.Valid(ok with { Options = [new("a", "A", BotCardAction.Goto)] }));
        Check("a link to an unknown screen is refused", !BotCardPolicy.Valid(ok with { Options = [new("a", "A", BotCardAction.Link, "https://example.test")] }));
        Check("menu carries no target", !BotCardPolicy.Valid(ok with { Options = [new("a", "A", BotCardAction.Menu, "x")] }));

        var fallback = BotCardPolicy.Fallback(ok.Prompt, ok.Options);
        Check("the plain-text version numbers the options", fallback == "What would you like help with?\n\n1. Icebreakers\n2. Explore Dating\n3. Main menu\n4. Ask the Swoovr team");
        Check("the plain-text version is a valid message", MessagingPolicy.CleanText(fallback) == fallback);
        Check("options round-trip through storage", BotCardPolicy.Read(BotCardPolicy.Write(ok.Options)).SequenceEqual(ok.Options));
        Check("stored actions are kebab case", BotCardPolicy.Write(ok.Options).Contains("\"handoff-offer\"") && BotCardPolicy.ActionWire(BotCardAction.HandoffCancel) == "handoff-cancel");
        Check("unreadable stored options read as none", BotCardPolicy.Read("not json").Count == 0);

        Check("typing a number picks it", BotCardPolicy.Typed(" 1 ", ok.Options)?.Id == "icebreakers");
        Check("typing a label picks it, ignoring case and punctuation", BotCardPolicy.Typed("main MENU!", ok.Options)?.Id == "menu");
        Check("accents are ignored", BotCardPolicy.Typed("ÍCEBREAKERS", ok.Options)?.Id == "icebreakers");
        Check("a link isn't a typed choice", BotCardPolicy.Typed("2", ok.Options) is null && BotCardPolicy.Typed("explore dating", ok.Options) is null);
        Check("an out-of-range number picks nothing", BotCardPolicy.Typed("9", ok.Options) is null && BotCardPolicy.Typed("0", ok.Options) is null);
        Check("other text picks nothing", BotCardPolicy.Typed("tell me a joke", ok.Options) is null && BotCardPolicy.Typed("", ok.Options) is null);
        Check("two options with one label pick nothing", BotCardPolicy.Typed("same", [Go("a", "Same"), Go("b", "same")]) is null);

        var card = new BotCard { Options = BotCardPolicy.Write(ok.Options) };
        Check("an open card's option may be chosen", BotCardPolicy.CanChoose(card, "icebreakers") == BotChoiceRefusal.None);
        Check("no card is not found", BotCardPolicy.CanChoose(null, "icebreakers") == BotChoiceRefusal.NotFound);
        Check("an option the card never offered is refused", BotCardPolicy.CanChoose(card, "book-a-table") == BotChoiceRefusal.UnknownOption);
        Check("a link is opened, never chosen", BotCardPolicy.CanChoose(card, "explore") == BotChoiceRefusal.LinkOnly);
        Check("an answered card is stale", BotCardPolicy.CanChoose(new BotCard { Options = card.Options, ChosenAt = DateTimeOffset.UtcNow }, "menu") == BotChoiceRefusal.Stale);
        Check("a replaced card is stale", BotCardPolicy.CanChoose(new BotCard { Options = card.Options, SupersededAt = DateTimeOffset.UtcNow }, "menu") == BotChoiceRefusal.Stale);

        Check("a card and a choice count like messages for the unanswered limit (PR 782)", MessagingPolicy.CountsAsUnanswered(MessageKind.BotCard) && MessagingPolicy.CountsAsUnanswered(MessageKind.BotChoice));
        Check("a bot's card is a reply for the web's waiting line", MessageText.IsReply(new Swoovr.Contracts.MessageView(Guid.NewGuid(), Guid.NewGuid(), false, "botCard", "", DateTimeOffset.UtcNow, false)));
        foreach (var key in BotLinks.All) Check($"the web has a route for '{key}'", BotCardText.Path(key, "dating") is ['/', ..]);
        Check("Explore opens in the chat's mode", BotCardText.Path(BotLinks.Explore, "business") == "/explore?mode=business");
        Check("an unknown key has no route", BotCardText.Path("https://example.test", null) is null && BotCardText.Path(null, null) is null);
        Console.WriteLine($"PASS: bot cards ({count} checks).");
    }
}
