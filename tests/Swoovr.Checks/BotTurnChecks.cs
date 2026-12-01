using Microsoft.Extensions.Configuration;
using Swoovr.Api.Bots;
using Swoovr.Domain;

/// <summary>
/// D506 (#764), pure logic: which member messages a bot answers, the reply's order in the thread, what a provider may return,
/// the back-off, the provider kill switch, and the structured provider's holding replies (D503: authored, no "AI").
/// </summary>
static class BotTurnChecks
{
    public static async Task Run()
    {
        var count = 0;
        void Check(string name, bool condition) { if (!condition) throw new Exception($"Bot turns: {name}"); count++; }

        Check("text is answered as text", BotTurnPolicy.InputFor(MessageKind.Text) == BotInputKind.Text);
        foreach (var kind in new[] { MessageKind.Photo, MessageKind.Location, MessageKind.Album, MessageKind.AlbumRequest, MessageKind.Meetup })
            Check($"{kind} is answered as something the bot can't read", BotTurnPolicy.InputFor(kind) == BotInputKind.Media);
        foreach (var kind in new[] { MessageKind.Farewell, MessageKind.System })
            Check($"{kind} is never answered", BotTurnPolicy.InputFor(kind) is null);

        var now = DateTimeOffset.UtcNow;
        Check("a reply is never before the newest message", BotTurnPolicy.SentAt(now, now.AddSeconds(1), 0) > now.AddSeconds(1));
        Check("a reply uses now when the chat is older", BotTurnPolicy.SentAt(now, now.AddSeconds(-1), 0) == now);
        Check("outputs are a microsecond apart, in order", BotTurnPolicy.SentAt(now, now, 1) - BotTurnPolicy.SentAt(now, now, 0) == TimeSpan.FromTicks(10)
            && BotTurnPolicy.SentAt(now, now, 0) > now);
        Check("back-off grows and is capped", BotTurnPolicy.Backoff(1) < BotTurnPolicy.Backoff(2) && BotTurnPolicy.Backoff(20) == TimeSpan.FromMinutes(5));

        BotTurnResult Result(string outcome, params string[] texts) => new(texts.Select(t => (BotOutput)new BotTextOutput(t)).ToList(), outcome);
        Check("a clean answer may be written", BotTurnPolicy.Acceptable(Result(BotOutcomes.Answered, "Hello")));
        Check("no output is refused", !BotTurnPolicy.Acceptable(Result(BotOutcomes.Answered)));
        Check("too many outputs are refused", !BotTurnPolicy.Acceptable(Result(BotOutcomes.Answered, Enumerable.Range(0, BotTurnPolicy.MaxOutputs + 1).Select(i => "Line " + i).ToArray())));
        Check("an unknown outcome is refused", !BotTurnPolicy.Acceptable(Result("booked-a-table", "Done")));
        Check("text over 2,000 characters is refused", !BotTurnPolicy.Acceptable(Result(BotOutcomes.Answered, new string('a', 2001))));
        Check("control characters are refused", !BotTurnPolicy.Acceptable(Result(BotOutcomes.Answered, "bell\a")));
        Check("untrimmed text is refused (it would be stored differently)", !BotTurnPolicy.Acceptable(Result(BotOutcomes.Answered, " padded ")));

        IConfiguration Config(string? provider) => new ConfigurationBuilder().AddInMemoryCollection(provider is null ? [] : [new("Bots:Provider", provider)]).Build();
        var structured = new BotStructuredProvider();
        Check("the default provider is structured", new BotProviderRouter([structured], Config(null)).Current.Key == BotProviders.Structured);
        Check("structured may be named", new BotProviderRouter([structured], Config("structured")).Current == structured);
        foreach (var other in new[] { "openai", "local-llm", "human" })
        {
            var refused = false;
            try { BotProviderRouter.Validate(Config(other)); } catch (InvalidOperationException) { refused = true; }
            var routerRefused = false;
            try { _ = new BotProviderRouter([structured], Config(other)); } catch (InvalidOperationException) { routerRefused = true; }
            Check($"kill switch: '{other}' stops the start", refused && routerRefused);
        }

        // A fake provider behind the same contract (#770 extensibility, no network): the router hands it the turn as is.
        var fake = new EchoProvider();
        var router = new BotProviderRouter([fake], Config(null));
        var context = new BotTurnContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), ConnectionModeIds.Business, null, null, new BotTurnInput(BotInputKind.Text, "hello"));
        var echoed = await router.Current.RespondAsync(context, default);
        Check("a provider gets ids, mode and input only", fake.Seen == context && echoed.Outputs is [BotTextOutput { Text: "You said: hello" }]);

        foreach (var mode in ConnectionModeIds.All)
        {
            var answer = await structured.RespondAsync(context with { ModeId = mode }, default);
            var text = answer.Outputs is [BotTextOutput t] ? t.Text : "";
            Check($"{mode}: one holding reply in the mode's voice", BotTurnPolicy.Acceptable(answer) && text.Contains(mode switch
            {
                ConnectionModeIds.Dating => "dating companion", ConnectionModeIds.Friends => "friendship companion",
                ConnectionModeIds.Activities => "activities companion", _ => "business companion",
            }) && answer.Outcome == BotOutcomes.Fallback);
            Check($"{mode}: never calls itself AI (D503)", !System.Text.RegularExpressions.Regex.IsMatch(text, @"\bAI\b"));
        }
        var media = await structured.RespondAsync(context with { Input = new BotTurnInput(BotInputKind.Media, null) }, default);
        Check("a photo gets the can't-read reply", media.Outputs is [BotTextOutput { Text: BotCopy.CantRead }]);
        Console.WriteLine($"PASS: bot turns ({count} checks).");
    }

    private sealed class EchoProvider : IBotResponseProvider
    {
        public BotTurnContext? Seen { get; private set; }
        public string Key => BotProviders.Structured;
        public Task<BotTurnResult> RespondAsync(BotTurnContext context, CancellationToken cancellationToken)
        {
            Seen = context;
            return Task.FromResult(new BotTurnResult([new BotTextOutput("You said: " + context.Input.Text)], BotOutcomes.Answered));
        }
    }
}
