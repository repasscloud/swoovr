using Swoovr.Domain;

/// <summary>D510 (#768), pure: who may act on a handoff, when its question is erased, and that reading one is logged as sensitive access.</summary>
static class BotHandoffChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(string name, bool condition) { if (!condition) throw new Exception($"Bot handoffs: {name}"); count++; }
        Guid staff = Guid.NewGuid(), other = Guid.NewGuid();
        var open = new BotHandoff { Status = BotHandoffStatus.Assigned, AssigneeId = other, Revision = 3 };
        Check("nothing to act on", BotHandoffPolicy.CanAct(null, 1, staff, false, false) == BotHandoffRefusal.NotFound);
        Check("a stale revision is refused", BotHandoffPolicy.CanAct(open, 2, staff, false, false) == BotHandoffRefusal.Stale);
        Check("someone else's item needs its assignee", BotHandoffPolicy.CanAct(open, 3, staff, false, true) == BotHandoffRefusal.NotAssignee);
        Check("an Admin may act on anyone's item", BotHandoffPolicy.CanAct(open, 3, staff, true, true) == BotHandoffRefusal.None);
        Check("a closed item can't change", BotHandoffPolicy.CanAct(new BotHandoff { Status = BotHandoffStatus.Resolved, Revision = 3 }, 3, staff, true, false) == BotHandoffRefusal.Closed);
        var now = DateTimeOffset.UtcNow;
        Check("the question stays while open", !BotHandoffPolicy.EraseDue(new BotHandoff { Status = BotHandoffStatus.Pending, Question = "q", CreatedAt = now.AddYears(-1) }, now));
        Check("the question stays for 90 days after closing", !BotHandoffPolicy.EraseDue(new BotHandoff { Status = BotHandoffStatus.Resolved, Question = "q", ClosedAt = now.AddDays(-89) }, now));
        Check("then it is erased", BotHandoffPolicy.EraseDue(new BotHandoff { Status = BotHandoffStatus.Cancelled, Question = "q", ClosedAt = now.AddDays(-91) }, now));
        var id = Guid.NewGuid();
        Check("reading one is a sensitive view", StaffAccessPolicy.Classify("GET", $"/api/admin/bot-handoffs/{id}", 200) is ("bot-handoff", var rid, "view") && rid == id.ToString());
        Check("the list is a sensitive query", StaffAccessPolicy.Classify("GET", "/api/admin/bot-handoffs", 200) is ("bot-handoff", null, "query"));
        Check("a reply is a sensitive change", StaffAccessPolicy.Classify("POST", $"/api/admin/bot-handoffs/{id}/reply", 200) is ("bot-handoff", _, "change"));
        Check("the waiting card is a valid card", BotCardPolicy.Valid(BotCopy.PendingCard()));
        // D527 (#860): Release, routing while a request is open, the relabelled card and the stamp.
        Check("D527 a waiting item can't be released", BotHandoffPolicy.CanRelease(new BotHandoff { Status = BotHandoffStatus.Pending, Revision = 1 }, 1, staff, true) == BotHandoffRefusal.NotClaimed);
        Check("D527 only its assignee (or an Admin) releases a claim", BotHandoffPolicy.CanRelease(open, 3, staff, false) == BotHandoffRefusal.NotAssignee
            && BotHandoffPolicy.CanRelease(open, 3, other, false) == BotHandoffRefusal.None && BotHandoffPolicy.CanRelease(open, 3, staff, true) == BotHandoffRefusal.None);
        Check("D527 a release at a stale revision is refused", BotHandoffPolicy.CanRelease(open, 2, other, false) == BotHandoffRefusal.Stale);
        Check("D527 with no open request the bot answers", BotHandoffPolicy.Route(false, true, BotInputKind.Text, "hello", false) == BotHandoffRoute.Bot);
        Check("D527 with the conversation on, text goes to the team", BotHandoffPolicy.Route(true, true, BotInputKind.Text, "Still waiting, thanks", false) == BotHandoffRoute.Team);
        Check("D527 with it off, the bot answers as before (D510)", BotHandoffPolicy.Route(true, false, BotInputKind.Text, "Still waiting, thanks", false) == BotHandoffRoute.Bot);
        Check("D527 a photo isn't passed on", BotHandoffPolicy.Route(true, true, BotInputKind.Media, null, false) == BotHandoffRoute.Media);
        Check("D527 card choices still reach the bot", BotHandoffPolicy.Route(true, true, BotInputKind.Choice, null, false) == BotHandoffRoute.Bot);
        Check("D527 Close request (the card, or its words) closes it either way", BotHandoffPolicy.Route(true, true, BotInputKind.Choice, null, true) == BotHandoffRoute.Close
            && BotHandoffPolicy.Route(true, true, BotInputKind.Text, "Close request", false) == BotHandoffRoute.Close
            && BotHandoffPolicy.Route(true, false, BotInputKind.Text, "cancel my request", false) == BotHandoffRoute.Close);
        Check("D527 close words only on their own", !BotHandoffPolicy.CloseWords("how do I close my account") && !BotHandoffPolicy.CloseWords("2") && BotHandoffPolicy.CloseWords(" Close my request! "));
        Check("D527 the waiting card says Close request", BotCopy.PendingCard().Options.Select(o => o.Label).SequenceEqual(["Main menu", BotCopy.CloseRequestLabel])
            && BotCopy.PendingCard(true) is { Options: [{ Id: BotCopy.CloseRequestOption, Action: BotCardAction.HandoffCancel }] } c && c.Prompt == BotCopy.HandoffConversationPrompt
            && BotCardPolicy.Valid(BotCopy.PendingCard(true)));
        Check("D527 the fixed lines are clean messages", new[] { BotCopy.HandoffConversationConsent, BotCopy.HandoffMediaNotShared, BotCopy.HandoffTextNotShared, BotCopy.HandoffConversationPrompt }
            .All(t => MessagingPolicy.CleanText(t) == t && !t.Contains("AI")));
        Check("D527 the stamp (no text) isn't a sensitive view", StaffAccessPolicy.Classify("GET", $"/api/admin/bot-handoffs/{id}/stamp", 200) is null);
        Check("D555 reading a request's quick links is logged on its own, not as a second view of the request",
            StaffAccessPolicy.Classify("GET", $"/api/admin/bot-handoffs/{id}/links", 200) is ("bot-handoff-links", var linksId, "view") && linksId == id.ToString()
            && StaffAccessPolicy.Classify("GET", $"/api/admin/bot-handoffs/{id}", 200) is ("bot-handoff", _, "view"));
        Check("D527 a release is a sensitive change", StaffAccessPolicy.Classify("POST", $"/api/admin/bot-handoffs/{id}/release", 200) is ("bot-handoff", _, "change"));
        // D555 (#893, Q224.3 A): staff quick links come from a fixed list of Swoovr pages, at most three, never a URL.
        Check("D555 fixed pages and a support case are known", StaffQuickLinks.Fixed.All(StaffQuickLinks.Known) && StaffQuickLinks.Known(StaffQuickLinks.Case(42)));
        Check("D555 a URL, an unknown page or a malformed case is not", !StaffQuickLinks.Known("https://example.com") && !StaffQuickLinks.Known("explore")
            && StaffQuickLinks.CaseId("support-case:007") is null && StaffQuickLinks.CaseId("support-case:-1") is null && StaffQuickLinks.CaseId("support-case:") is null
            && StaffQuickLinks.CaseId("support-case:12 ") is null && StaffQuickLinks.CaseId("support-case:12") == 12);
        Check("D555 no links is fine", StaffQuickLinks.Clean(null) is { Keys.Count: 0, Invalid: false } && StaffQuickLinks.Store([]) is null);
        Check("D555 repeats collapse", StaffQuickLinks.Clean(["safety", "safety", "terms"]) is { Invalid: false, Keys: ["safety", "terms"] });
        Check("D555 more than three is refused, never trimmed", StaffQuickLinks.Clean(["safety", "terms", "privacy", "report"]).Invalid);
        Check("D555 any unknown key refuses the reply", StaffQuickLinks.Clean(["safety", "https://example.com"]).Invalid);
        Check("D555 stored keys read back, unknown ones dropped", StaffQuickLinks.Read(StaffQuickLinks.Store(["support-new", "support-case:9"])) is ["support-new", "support-case:9"]
            && StaffQuickLinks.Read("safety javascript:alert(1) terms") is ["safety", "terms"] && StaffQuickLinks.Read(null).Count == 0);
        Check("D555 three of the longest case keys fit the column", StaffQuickLinks.Store([StaffQuickLinks.Case(long.MaxValue), StaffQuickLinks.Case(long.MaxValue - 1), StaffQuickLinks.Case(long.MaxValue - 2)])!.Length <= StaffQuickLinks.StoredMax);
        Check("D555 every key the server accepts has a member route and label inside Swoovr", StaffQuickLinks.Fixed.Append(StaffQuickLinks.Case(31))
            .All(k => Swoovr.Client.StaffLinkText.Path(k) is { } path && path.StartsWith('/') && !path.StartsWith("//") && Swoovr.Client.StaffLinkText.Label(k) is { Length: > 0 }));
        Check("D555 the member route for a case is that case", Swoovr.Client.StaffLinkText.Path("support-case:31") == "/me/support/31" && Swoovr.Client.StaffLinkText.Path("https://example.com") is null);
        Check("D555 the links list is a sensitive view", StaffAccessPolicy.Classify("GET", $"/api/admin/bot-handoffs/{id}/links", 200) is not null);
        // D556 (#893, Q224.1 A): member photos in a bot request.
        Check("D556 the purpose fits media_items.purpose (16)", HandoffPhotoPolicy.Purpose.Length <= 16);
        Check("D556 the limits are the owner's: 10 a day, 3 a message", HandoffPhotoPolicy.PerDay == 10 && HandoffPhotoPolicy.MaxPerMessage == 3 && HandoffPhotoPolicy.MaxPerMessage >= 1);
        MediaItem Photo(MediaStatus status, string? key, DateTimeOffset? removed = null) => new() { Id = Guid.NewGuid(), Status = status, ObjectKey = key, RemovedAt = removed, ScreenedAt = now, Purpose = HandoffPhotoPolicy.Purpose };
        Check("D556 staff states", HandoffPhotoPolicy.StaffState(Photo(MediaStatus.Pending, "quarantine/x")) == "checking" && HandoffPhotoPolicy.StaffState(Photo(MediaStatus.Passed, "handoff/x")) == "ready"
            && HandoffPhotoPolicy.StaffState(Photo(MediaStatus.Uncertain, "handoff/x")) == "flagged" && HandoffPhotoPolicy.StaffState(Photo(MediaStatus.Blocked, "evidence/x")) == "withheld"
            && HandoffPhotoPolicy.StaffState(Photo(MediaStatus.Passed, "handoff/x", now)) == "removed" && HandoffPhotoPolicy.StaffState(null) == "removed");
        Check("D556 only a screened, kept photo opens; never a blocked or sealed one", HandoffPhotoPolicy.Openable(Photo(MediaStatus.Passed, "handoff/x")) && HandoffPhotoPolicy.Openable(Photo(MediaStatus.Uncertain, "handoff/x"))
            && !HandoffPhotoPolicy.Openable(Photo(MediaStatus.Blocked, "evidence/x")) && !HandoffPhotoPolicy.Openable(Photo(MediaStatus.Pending, "quarantine/x"))
            && !HandoffPhotoPolicy.Openable(Photo(MediaStatus.Passed, "evidence/x")) && !HandoffPhotoPolicy.Openable(Photo(MediaStatus.Passed, "handoff/x", now)));
        Check("D556 the sender's states never tell a blocked photo from a refused one", HandoffPhotoPolicy.MemberState(MediaStatus.Blocked) == HandoffPhotoPolicy.MemberState(MediaStatus.Rejected)
            && HandoffPhotoPolicy.MemberState(MediaStatus.Uncertain) == HandoffPhotoPolicy.MemberState(MediaStatus.Passed) && HandoffPhotoPolicy.MemberState(MediaStatus.Pending) == "team-checking"
            && Swoovr.Client.PhotoText.ChatState("team-sent").Length > 0 && Swoovr.Client.PhotoText.ChatState("team-checking").Length > 0);
        Check("D556 the photo lines are clean messages", new[] { BotCopy.HandoffConversationConsentPhotos, BotCopy.HandoffPlacesNotShared, BotCopy.HandoffPhotoNotShared }
            .All(t => MessagingPolicy.CleanText(t) == t && !t.Contains("AI")) && BotCopy.HandoffConversationConsentPhotos.Contains("photos"));
        Check("PR 926 the stamp's photo value is the states in order, nothing else", Swoovr.Contracts.BotHandoffStamp.PhotoStates(["ready", "checking", "withheld"]) == "ready,checking,withheld"
            && Swoovr.Contracts.BotHandoffStamp.PhotoStates([]) == "" && new Swoovr.Contracts.BotHandoffStamp("open", 3, 2).Photos == "");
        Check("PR 926 a handoff media link reads back as its own variant", MediaPolicy.ReadLink(Enumerable.Repeat((byte)7, 32).ToArray(),
            MediaPolicy.Link(Enumerable.Repeat((byte)7, 32).ToArray(), id, "handoff", DateTimeOffset.UtcNow.AddMinutes(5)), DateTimeOffset.UtcNow) is ({ } linkMedia, "handoff") && linkMedia == id);
        Check("D556 opening a photo is a sensitive change", StaffAccessPolicy.Classify("POST", $"/api/admin/bot-handoffs/{id}/photos/{Guid.NewGuid()}/view", 200) is ("bot-handoff", _, "change"));
        Console.WriteLine($"PASS: bot handoffs ({count} checks).");
    }
}
