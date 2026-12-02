using Swoovr.Domain;

/// <summary>D112 request and block rules: who may send, who may answer, the limits, and blocks both ways.</summary>
static class ConnectionRequestChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Connection request check failed: " + what); checks++; }

        var now = DateTimeOffset.Parse("2026-10-24T00:00:00Z");
        var ok = new RequestFacts(SenderIsBot: false, SameAccount: false, Separated: false, RecipientShownToSender: true,
            Connected: false, Pending: false, DeclinedAt: null, SentInWindow: 0);
        Expect(ConnectionRequestPolicy.CanSend(ok, now) == RequestRefusal.None, "a member to someone shown to them");
        Expect(ConnectionRequestPolicy.CanSend(ok with { SenderIsBot = true }, now) == RequestRefusal.SenderIsBot, "a bot never initiates (Q11 rule 50)");
        Expect(ConnectionRequestPolicy.CanSend(ok with { SenderIsBot = true, RecipientShownToSender = false }, now) == RequestRefusal.SenderIsBot, "the bot rule comes first");
        foreach (var (what, facts) in new (string, RequestFacts)[] { ("self", ok with { SameAccount = true }), ("blocked either way", ok with { Separated = true }),
            ("not shown in this mode (off, hidden, unknown)", ok with { RecipientShownToSender = false }) })
            Expect(ConnectionRequestPolicy.CanSend(facts, now) == RequestRefusal.NotAvailable, what + " reads as not available");
        Expect(ConnectionRequestPolicy.CanSend(ok with { Separated = true, Connected = true, Pending = true }, now) == RequestRefusal.NotAvailable,
            "a block hides that they were connected or had a request");
        Expect(ConnectionRequestPolicy.CanSend(ok with { Connected = true }, now) == RequestRefusal.AlreadyConnected, "already connected");
        Expect(ConnectionRequestPolicy.CanSend(ok with { Pending = true }, now) == RequestRefusal.AlreadyPending, "one pending per pair and mode");
        Expect(ConnectionRequestPolicy.CanSend(ok with { DeclinedAt = now.AddDays(-29) }, now) == RequestRefusal.RecentlyDeclined, "declined 29 days ago");
        Expect(ConnectionRequestPolicy.CanSend(ok with { DeclinedAt = now.AddDays(-30) }, now) == RequestRefusal.None, "declined 30 days ago may ask again");
        Expect(ConnectionRequestPolicy.CanSend(ok with { SentInWindow = 19 }, now) == RequestRefusal.None, "the 20th request of the day");
        Expect(ConnectionRequestPolicy.CanSend(ok with { SentInWindow = 20 }, now) == RequestRefusal.RateLimited, "the 21st is rate limited");

        // D534 (issue 833): the recipient paused new requests in this mode.
        var paused = ok with { RecipientPausedRequests = true };
        Expect(ConnectionRequestPolicy.CanSend(paused, now) == RequestRefusal.RequestsPaused, "a paused recipient takes no new request");
        Expect(ConnectionRequestPolicy.CanSend(paused with { SentInWindow = 0 }, now) == RequestRefusal.RequestsPaused
            && ConnectionRequestPolicy.CanSend(paused with { SentInWindow = 19 }, now) == RequestRefusal.RequestsPaused, "however few requests the sender has sent (no way around it)");
        Expect(ConnectionRequestPolicy.CanSend(paused with { Separated = true }, now) == RequestRefusal.NotAvailable
            && ConnectionRequestPolicy.CanSend(paused with { RecipientShownToSender = false }, now) == RequestRefusal.NotAvailable,
            "a block or an unseen person still reads as not available, never as paused");
        Expect(ConnectionRequestPolicy.CanSend(paused with { SenderIsBot = true }, now) == RequestRefusal.SenderIsBot, "the bot rule still comes first");
        Expect(ConnectionRequestPolicy.CanSend(paused with { Connected = true }, now) == RequestRefusal.AlreadyConnected
            && ConnectionRequestPolicy.CanSend(paused with { Pending = true }, now) == RequestRefusal.AlreadyPending,
            "an existing connection or pending request is reported as before (both already know of it)");
        Expect(ConnectionRequestPolicy.CanSend(ok with { SentInWindow = 20 }, now) == RequestRefusal.RateLimited
            && ConnectionRequestPolicy.CanSend(ok with { SentInWindow = 19 }, now) == RequestRefusal.None, "the daily limit is unchanged by the pause");
        Expect(ConnectionRequestPolicy.TakesRequests(null), "no mode row reads as open");
        Expect(ConnectionRequestPolicy.TakesRequests(new MemberMode { ModeId = "dating" }), "open by default");
        Expect(!ConnectionRequestPolicy.TakesRequests(new MemberMode { ModeId = "dating", RequestsPausedAt = now }), "paused once the time is set");
        Expect(ConnectionRequestPolicy.TakesRequests(new MemberMode { ModeId = "dating", Visible = false }), "hiding the profile is a separate setting");

        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Expect(ConnectionRequest.Pair(a, b) == ConnectionRequest.Pair(b, a), "the pair is the same whichever way the request goes");
        var request = new ConnectionRequest { FromAccountId = a, ToAccountId = b, Status = ConnectionRequestStatus.Pending };
        Expect(ConnectionRequestPolicy.MayAnswer(request, b, ConnectionRequestPolicy.Answer.Accept), "the recipient accepts");
        Expect(ConnectionRequestPolicy.MayAnswer(request, b, ConnectionRequestPolicy.Answer.Decline), "the recipient declines");
        Expect(!ConnectionRequestPolicy.MayAnswer(request, a, ConnectionRequestPolicy.Answer.Accept), "the sender can't accept their own request");
        Expect(ConnectionRequestPolicy.MayAnswer(request, a, ConnectionRequestPolicy.Answer.Withdraw), "the sender withdraws");
        Expect(!ConnectionRequestPolicy.MayAnswer(request, b, ConnectionRequestPolicy.Answer.Withdraw), "the recipient can't withdraw");
        foreach (var answer in Enum.GetValues<ConnectionRequestPolicy.Answer>())
            Expect(!ConnectionRequestPolicy.MayAnswer(request, c, answer), $"a third member can't {answer}");
        Expect(ConnectionRequestPolicy.Outcome(ConnectionRequestPolicy.Answer.Accept) == ConnectionRequestStatus.Accepted
            && ConnectionRequestPolicy.Outcome(ConnectionRequestPolicy.Answer.Decline) == ConnectionRequestStatus.Declined
            && ConnectionRequestPolicy.Outcome(ConnectionRequestPolicy.Answer.Withdraw) == ConnectionRequestStatus.Withdrawn, "outcomes");

        Block[] blocks = [new() { BlockerAccountId = a, BlockedAccountId = b }];
        Expect(BlockPolicy.Separated(blocks, a, b) && BlockPolicy.Separated(blocks, b, a), "a block works both ways");
        Expect(!BlockPolicy.Separated(blocks, a, c) && !BlockPolicy.Separated(blocks, c, b), "and only between those two");

        // D533 (issue 838): the optional introduction.
        Expect(RequestIntroductionPolicy.Max == 280 && Swoovr.Contracts.RequestIntroductionLimits.Max == RequestIntroductionPolicy.Max, "280 characters, the same in the web's counter");
        Expect(RequestIntroductionPolicy.Clean(null) is null && RequestIntroductionPolicy.Clean("   \n ") is null, "blank means no introduction");
        Expect(RequestIntroductionPolicy.Clean("  Hi there\r\nI'm new here  ") == "Hi there\nI'm new here", "trimmed, Windows line endings made plain");
        Expect(RequestIntroductionPolicy.Check(null) == PictureTextError.None, "no introduction is fine");
        Expect(RequestIntroductionPolicy.Check("Hi! I saw we both like bushwalking. Fancy a coffee some time?") == PictureTextError.None, "an ordinary introduction");
        Expect(RequestIntroductionPolicy.Check(new string('a', 280)) == PictureTextError.None && RequestIntroductionPolicy.Check(new string('a', 281)) == PictureTextError.TooLong, "280 allowed, 281 refused");
        Expect(RequestIntroductionPolicy.Check("one\ntwo\nthree\nfour\nfive") == PictureTextError.None
            && RequestIntroductionPolicy.Check("1\n2\n3\n4\n5\n6") == PictureTextError.ControlCharacters, "up to five lines");
        Expect(RequestIntroductionPolicy.Check("tab\there") == PictureTextError.ControlCharacters && RequestIntroductionPolicy.Check("bell\u0007") == PictureTextError.ControlCharacters, "no other control characters");
        foreach (var contact in new[] { "mail me at someone@example.test", "see https://example.test", "www.example.test", "find me on example.com", "I'm @fictional_handle",
                     "call 0400 000 000", "+61 400 000 000" })
            Expect(RequestIntroductionPolicy.Check(contact) == PictureTextError.ContactDetails, "contact details refused: " + contact);
        var introduced = new ConnectionRequest { FromAccountId = a, ToAccountId = b, Status = ConnectionRequestStatus.Pending, Introduction = "Hello from a fictional member" };
        Expect(RequestIntroductionPolicy.Shown(introduced) == "Hello from a fictional member", "shown while pending");
        foreach (var settled in new[] { ConnectionRequestStatus.Accepted, ConnectionRequestStatus.Declined, ConnectionRequestStatus.Withdrawn, ConnectionRequestStatus.Cancelled,
                     ConnectionRequestStatus.Ended, ConnectionRequestStatus.Disconnected })
            Expect(RequestIntroductionPolicy.Shown(new ConnectionRequest { Status = settled, Introduction = "Hello" }) is null, $"hidden once {settled}");
        Expect(ContentRemovalPolicy.ValidTarget("request-introduction", null, null, Guid.NewGuid().ToString("D"))
            && !ContentRemovalPolicy.ValidTarget("request-introduction", null, null, null) && !ContentRemovalPolicy.ValidTarget("request-introduction", "friends", null, Guid.NewGuid().ToString("D"))
            && !ContentRemovalPolicy.ValidTarget("request-introduction", null, null, Guid.Empty.ToString("D")), "staff remove an introduction named by its request");
        Expect((int)TextHarmSource.RequestIntroduction == 7, "the screening source is appended (stored as an int)");

        Console.WriteLine($"PASS: {checks} connection request cases (bots never initiate, one pending per pair and mode, 30-day wait after a decline, 20 a day, a paused recipient (D534), only the recipient answers and only the sender withdraws, blocks both ways and indistinguishable from not available; D533 introductions: 280 characters, five lines, no contact details, shown only while pending).");
    }
}
