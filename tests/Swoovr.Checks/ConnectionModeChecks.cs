using Swoovr.Domain;

/// <summary>D92 mode rules: stable ids, per-mode settings, intentions, profile text and who Explore may show.</summary>
static class ConnectionModeChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Connection mode check failed: " + what); checks++; }

        Expect(ConnectionModeIds.All.SequenceEqual(["dating", "friends", "activities", "business"]), "exactly the four D92 modes, no travel");

        var dating = new ConnectionMode { Id = "dating", Label = "Dating", Available = true };
        var hidden = new ConnectionMode { Id = "business", Label = "Business", Available = false };
        var serious = new ModeIntention { Id = Guid.NewGuid(), ModeId = "dating", Label = "fictional chip", Available = true };
        var retired = new ModeIntention { Id = Guid.NewGuid(), ModeId = "dating", Label = "retired chip", Available = false };
        var otherMode = new ModeIntention { Id = Guid.NewGuid(), ModeId = "friends", Label = "friends chip", Available = true };
        ModeIntention[] offered = [serious, retired, otherMode];
        ModeChangeError Save(IReadOnlyCollection<Guid> requested, ConnectionMode? mode = null) =>
            ModeSettingsPolicy.Check(mode ?? dating, requested, [], offered).Error;
        Expect(Save([]) == ModeChangeError.None, "no intentions is fine");
        Expect(Save([serious.Id]) == ModeChangeError.None, "an offered intention");
        Expect(ModeSettingsPolicy.Check(null, [], [], offered).Error == ModeChangeError.UnknownMode, "unknown mode");
        Expect(Save([], hidden) == ModeChangeError.ModeUnavailable, "unavailable mode");
        Expect(Save([retired.Id]) == ModeChangeError.UnknownIntention, "adding a retired intention");
        Expect(Save([otherMode.Id]) == ModeChangeError.UnknownIntention, "another mode's intention");
        Expect(Save([Guid.NewGuid()]) == ModeChangeError.UnknownIntention, "made-up intention");

        // Q16: ten chips a mode, five at most; duplicates count once.
        var ten = Enumerable.Range(1, 10).Select(i => new ModeIntention { Id = Guid.NewGuid(), ModeId = "dating", Label = "chip " + i, Available = true }).ToList();
        ModeIntention[] full = [.. ten, retired];
        Expect(ModeSettingsPolicy.Check(dating, ten.Take(5).Select(i => i.Id).ToList(), [], full).Error == ModeChangeError.None, "five is allowed");
        Expect(ModeSettingsPolicy.Check(dating, ten.Take(6).Select(i => i.Id).ToList(), [], full).Error == ModeChangeError.TooManyIntentions, "six is refused");
        Expect(ModeSettingsPolicy.Check(dating, [.. ten.Take(5).Select(i => i.Id), ten[0].Id, ten[1].Id], [], full) is { Error: ModeChangeError.None, Stored.Count: 5 },
            "duplicates count once");

        // D113 (Q16 rule 16): a chip retired after it was picked stays stored and hidden, doesn't count, never blocks a save.
        var held = new[] { ten[0].Id, retired.Id };
        var kept = ModeSettingsPolicy.Check(dating, [ten[0].Id], held, full);
        Expect(kept.Error == ModeChangeError.None && kept.Stored.Contains(retired.Id), "a held retired chip survives a save that leaves it out");
        Expect(ModeSettingsPolicy.Check(dating, [ten[0].Id, retired.Id], held, full) is { Error: ModeChangeError.None, Stored.Count: 2 },
            "resending a held retired chip is not an addition");
        Expect(ModeSettingsPolicy.Check(dating, ten.Take(5).Select(i => i.Id).ToList(), held, full) is { Error: ModeChangeError.None, Stored.Count: 6 },
            "a held retired chip doesn't count towards the five");
        Expect(ModeSettingsPolicy.Check(dating, [], held, full).Stored.SequenceEqual([retired.Id]), "clearing every chip keeps the retired one hidden");
        Expect(ModeSettingsPolicy.Check(dating, [ten[0].Id], [otherMode.Id], full).Stored.SequenceEqual([ten[0].Id]), "nothing from another mode is carried over");

        // The approved set as seeded (D106, D113): forty chips, ten per mode, fixed distinct ids, labels within the column.
        var seed = Swoovr.Infrastructure.Persistence.IntentionChips.All;
        Expect(seed.Count == 40 && ConnectionModeIds.All.All(m => seed.Count(i => i.ModeId == m) == 10), "forty chips, ten per mode");
        Expect(seed.Select(i => i.Id).Distinct().Count() == 40 && seed.All(i => i.Available && i.Label.Length is > 0 and <= 40), "distinct ids, active, labels fit");
        Expect(seed[0] is { Label: "Long-term relationship", SortOrder: 1 } && seed[0].Id == Guid.Parse("00000016-0001-4000-8000-000000000001"), "first Dating chip id");
        Expect(seed[^1] is { ModeId: "business", Label: "Knowledge sharing", SortOrder: 10 } && seed[^1].Id == Guid.Parse("00000016-0004-4000-8000-000000000010"), "last Business chip id");

        Expect(ProfileTextPolicy.Clean("  Fictional Sam  ") == "Fictional Sam" && ProfileTextPolicy.Clean("   ") is null, "trim and blank clears");
        Expect(ProfileTextPolicy.Check("Sam", "Line one\nline two") == ProfileTextError.None, "plain text with line breaks in about");
        Expect(ProfileTextPolicy.Check(new string('a', 41), null) == ProfileTextError.DisplayNameTooLong, "name length");
        Expect(ProfileTextPolicy.Check(null, new string('a', 501)) == ProfileTextError.AboutTooLong, "about length");
        Expect(ProfileTextPolicy.Check("Sam\u0007", null) == ProfileTextError.ControlCharacters, "control characters in name");
        Expect(ProfileTextPolicy.Check("Sam\nLee", null) == ProfileTextError.ControlCharacters, "line break in display name");
        Expect(!Enum.GetNames<ProfileTextError>().Any(n => n.Contains("Area")) && typeof(MemberProfile).GetProperty("Area") is null, "D350: Area is gone from the profile");

        var person = new DiscoveryCandidate(AccountStatus.Active, AgeStatus.Attested, BetaActive: true, Bot: false, DisplayName: "Fictional Sam");
        Expect(DiscoveryEligibility.Discoverable(person), "active adult on the beta with a name");
        foreach (var (label, changed) in new (string, DiscoveryCandidate)[] {
            ("locked", person with { Status = AccountStatus.Locked }), ("suspended", person with { Status = AccountStatus.Suspended }),
            ("underage", person with { Age = AgeStatus.Underage }), ("no 18+ record", person with { Age = AgeStatus.Unconfirmed }),
            ("age check pending", person with { Age = AgeStatus.NeedsVerification }), ("not on the beta", person with { BetaActive = false }),
            ("no name", person with { DisplayName = " " }) })
            Expect(!DiscoveryEligibility.Discoverable(changed), label + " is never shown");
        foreach (var age in new[] { AgeStatus.SelfDeclaredAdult, AgeStatus.Verified, AgeStatus.AdultOverride })
            Expect(DiscoveryEligibility.Discoverable(person with { Age = age }), age + " counts as adult");

        MemberMode On(bool visible = true) => new() { ModeId = "dating", Enabled = true, Visible = visible };
        Expect(DiscoveryEligibility.ShownIn("dating", dating, On(), On(), person), "both on, visible");
        Expect(!DiscoveryEligibility.ShownIn("dating", dating, null, On(), person), "viewer never turned the mode on");
        Expect(!DiscoveryEligibility.ShownIn("dating", dating, new MemberMode { ModeId = "dating", Enabled = false }, On(), person), "viewer turned it off");
        Expect(!DiscoveryEligibility.ShownIn("dating", dating, On(), On(visible: false), person), "person hid themselves");
        Expect(!DiscoveryEligibility.ShownIn("dating", dating, On(), new MemberMode { ModeId = "dating", Enabled = false, Visible = true }, person), "visible but off");
        Expect(!DiscoveryEligibility.ShownIn("dating", dating, On(), new MemberMode { ModeId = "friends", Enabled = true, Visible = true }, person), "another mode's setting");
        Expect(!DiscoveryEligibility.ShownIn("dating", new ConnectionMode { Id = "dating", Available = false }, On(), On(), person), "mode switched off in configuration");
        Expect(!DiscoveryEligibility.ShownIn("dating", dating, On(), On(), person with { BetaActive = false }), "mode never bypasses the gate");

        // D535 (issue 832): a paused mode is out of discovery both ways, except between people already related in it.
        var pausedAt = DateTimeOffset.Parse("2026-12-03T00:00:00Z");
        var pausedPerson = new MemberMode { ModeId = "dating", Enabled = true, Visible = true, PausedAt = pausedAt };
        Expect(!DiscoveryEligibility.ShownIn("dating", dating, On(), pausedPerson, person), "a paused person isn't shown to new people");
        Expect(!DiscoveryEligibility.ShownIn("dating", dating, pausedPerson, On(), person), "a paused viewer sees no new people");
        Expect(DiscoveryEligibility.ShownIn("dating", dating, On(), pausedPerson, person, related: true)
            && DiscoveryEligibility.ShownIn("dating", dating, pausedPerson, On(), person, related: true), "a connection or pending request still opens");
        Expect(!DiscoveryEligibility.ShownIn("dating", dating, On(), new MemberMode { ModeId = "dating", Enabled = true, Visible = false, PausedAt = pausedAt }, person, related: true), "related never overrides Show my profile");
        Expect(!DiscoveryEligibility.ShownIn("dating", dating, On(), pausedPerson, person with { Status = AccountStatus.Suspended }, related: true), "or account state");
        Expect(DiscoveryEligibility.ShownIn("friends", new ConnectionMode { Id = "friends", Available = true },
            new MemberMode { ModeId = "friends", Enabled = true }, new MemberMode { ModeId = "friends", Enabled = true, Visible = true }, person), "pausing Dating leaves Friends alone");
        Expect(DiscoveryEligibility.Paused(pausedPerson) && !DiscoveryEligibility.Paused(On()) && !DiscoveryEligibility.Paused(null), "paused only while the time is set");
        Expect(!ConnectionRequestPolicy.TakesRequests(pausedPerson) && ConnectionRequestPolicy.TakesRequests(On()), "a paused mode takes no new requests (D534 switch or not)");
        var facts = new RequestFacts(false, false, false, true, false, false, null, 0);
        Expect(ConnectionRequestPolicy.CanSend(facts with { SenderModePaused = true }, pausedAt) == RequestRefusal.SenderModePaused, "a paused member resumes before sending");
        Expect(ConnectionRequestPolicy.CanSend(facts with { SenderModePaused = true, SenderIsBot = true }, pausedAt) == RequestRefusal.SenderIsBot, "the bot rule still comes first");
        Expect(ConnectionRequestPolicy.CanSend(facts with { SenderModePaused = true, RecipientShownToSender = false }, pausedAt) == RequestRefusal.SenderModePaused,
            "the sender's own pause is said before anything about the other person");

        // Q11: staff are ordinary members (there is no staff exclusion to pass); bots only in authorised modes.
        var botPerson = person with { Bot = true, BotModes = new HashSet<string> { "dating" } };
        Expect(DiscoveryEligibility.ShownIn("dating", dating, On(), On(), botPerson), "bot in an authorised mode");
        Expect(!DiscoveryEligibility.ShownIn("dating", dating, On(), On(), botPerson with { BotModes = new HashSet<string> { "friends" } }), "bot in a mode not authorised");
        Expect(!DiscoveryEligibility.ShownIn("dating", dating, On(), On(), person with { Bot = true }), "bot with no authorisations");
        Expect(!DiscoveryEligibility.ShownIn("dating", dating, On(), On(visible: false), botPerson), "authorised but switched off by the bot");
        Expect(!DiscoveryEligibility.ShownIn("dating", dating, On(), On(), botPerson with { Status = AccountStatus.Suspended }), "authorisation never bypasses account state");
        Expect(DiscoveryEligibility.ShownIn("dating", dating, On(), On(), person with { BotModes = new HashSet<string>() }), "bot authorisations mean nothing for people");
        Expect(DiscoveryEligibility.MaySwitchOn(true, new HashSet<string> { "dating" }, "dating") && !DiscoveryEligibility.MaySwitchOn(true, new HashSet<string> { "dating" }, "business"),
            "a bot switches on only authorised modes");
        Expect(DiscoveryEligibility.MaySwitchOn(false, new HashSet<string>(), "business"), "people switch on any mode");

        Console.WriteLine($"PASS: {checks} connection mode cases (four stable ids, per-mode intentions and the five limit, retired chips kept (D113), the forty seeded chips, profile text limits, discovery eligibility both ways, paused modes (D535), staff included, bots only where authorised).");
    }
}
