using Swoovr.Domain;

/// <summary>
/// Slice R rules: reciprocal matching (excluded chips both ways, D140; Dating "show me" both ways, D138), the viewer's
/// own filters (D137) with Plus filters only on Plus (D151), filter and identity validation, and visitor visibility.
/// </summary>
static class MatchingChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Matching check failed: " + what); checks++; }
        Guid C(int n) => new($"00000000-0000-0000-0000-{n:000000000000}");
        HashSet<Guid> Set(params int[] n) => n.Select(C).ToHashSet();
        MatchFacts F(int? age = 30, HashSet<Guid>? chips = null, HashSet<Guid>? excluded = null, bool id = false, string? gender = "woman",
            string[]? showMe = null, double? lat = null, double? lon = null) =>
            new(age, chips ?? [], excluded ?? [], id, gender, showMe ?? ["man", "woman", "non-binary", "another"], lat, lon);

        // Reciprocity (D138, D140).
        Expect(MatchPolicy.Reciprocal("friends", F(), F()), "no exclusions, not Dating");
        Expect(!MatchPolicy.Reciprocal("friends", F(excluded: Set(1)), F(chips: Set(1))), "the viewer excluded the person's chip");
        Expect(!MatchPolicy.Reciprocal("friends", F(chips: Set(1)), F(excluded: Set(1))), "the person excluded the viewer's chip (both ways)");
        Expect(MatchPolicy.Reciprocal("friends", F(chips: Set(1)), F(chips: Set(1))), "a chip alone never excludes");
        Expect(MatchPolicy.Reciprocal("dating", F(gender: "woman", showMe: ["man"]), F(gender: "man", showMe: ["woman"])), "each in the other's show me");
        Expect(!MatchPolicy.Reciprocal("dating", F(gender: "woman", showMe: ["man"]), F(gender: "man", showMe: ["man"])), "one-sided show me");
        Expect(!MatchPolicy.Reciprocal("dating", F(gender: null), F()), "no gender, no Dating");
        Expect(!MatchPolicy.Reciprocal("dating", F(), F(showMe: [])), "no show me, no Dating");
        Expect(MatchPolicy.Reciprocal("friends", F(gender: "woman", showMe: ["man"]), F(gender: "woman", showMe: ["man"])), "show me is Dating-only");
        // Q57 (D161): "prefer not to say" stays discoverable to any show me; their own show me still decides what they see.
        Expect(MatchPolicy.Reciprocal("dating", F(gender: "man", showMe: ["woman"]), F(gender: "unsaid", showMe: ["man"])), "prefer not to say is discoverable");
        Expect(!MatchPolicy.Reciprocal("dating", F(gender: "man", showMe: ["woman"]), F(gender: "unsaid", showMe: ["woman"])), "their own show me still applies");
        Expect(MatchPolicy.Reciprocal("dating", F(gender: "unsaid", showMe: ["woman"]), F(gender: "woman", showMe: ["man"])), "not limited to others who prefer not to say");
        Expect(MatchPolicy.Reciprocal("dating", F(gender: "woman", showMe: ["another"]), F(gender: "another", showMe: ["woman"])), "another gender is an inclusive show me category");
        Expect(!MatchPolicy.Reciprocal("dating", F(gender: "woman", showMe: ["man"]), F(gender: "another", showMe: ["woman"])), "another isn't in a show me that leaves it out");
        Expect(MatchPolicy.Reciprocal("dating", F(gender: "another", showMe: ["woman"]), F(gender: "woman", showMe: ["another"])), "another isn't limited to others who chose another");
        Expect(MatchPolicy.DatingReady(F()) && !MatchPolicy.DatingReady(F(gender: null)) && !MatchPolicy.DatingReady(F(showMe: [])), "Dating readiness");
        Expect(MatchPolicy.Reciprocal("dating", F(), F(gender: null, showMe: []) with { Bot = true }), "an authorised bot needs no show me");
        Expect(!MatchPolicy.Reciprocal("dating", F(excluded: Set(1)), F(chips: Set(1)) with { Bot = true }), "excluded chips still apply to bots");

        // The viewer's filters (D137).
        var free = PlanTier.Free;
        Expect(MatchPolicy.FilterAllows(null, F(), F(), free), "no filter");
        Expect(!MatchPolicy.FilterAllows(new ModeFilter { MinAge = 35 }, F(), F(age: 30), free), "below the age range");
        Expect(!MatchPolicy.FilterAllows(new ModeFilter { MaxAge = 25 }, F(), F(age: 30), free), "above the age range");
        Expect(MatchPolicy.FilterAllows(new ModeFilter { MinAge = 30, MaxAge = 30 }, F(), F(age: 30), free), "inclusive range");
        Expect(MatchPolicy.FilterAllows(new ModeFilter { RequiredChips = [C(1), C(2)] }, F(), F(chips: Set(2)), free), "any required chip");
        Expect(!MatchPolicy.FilterAllows(new ModeFilter { RequiredChips = [C(1), C(2)], RequiredMatch = ChipMatch.All }, F(), F(chips: Set(2)), free), "all required chips");
        Expect(!MatchPolicy.FilterAllows(new ModeFilter { RequiredChips = [C(1)] }, F(), F(), free), "required chip missing");
        Expect(!MatchPolicy.FilterAllows(new ModeFilter { IdVerifiedOnly = true }, F(), F(id: false), free), "ID Verified only");
        Expect(MatchPolicy.FilterAllows(new ModeFilter { IdVerifiedOnly = true }, F(), F(id: true), free), "ID Verified person");
        // D486 (DEFAULT, #718): Photo Verified only. PhotoVerified is already false for an expired badge (FactsAsync, D469).
        Expect(!MatchPolicy.FilterAllows(new ModeFilter { PhotoVerifiedOnly = true }, F(), F(), free), "Photo Verified only");
        Expect(MatchPolicy.FilterAllows(new ModeFilter { PhotoVerifiedOnly = true }, F(), F() with { PhotoVerified = true }, free), "Photo Verified person");
        Expect(!MatchPolicy.FilterAllows(new ModeFilter { PhotoVerifiedOnly = true }, F(), F(id: true), free), "ID Verified isn't Photo Verified");
        Expect(MatchPolicy.FilterAllows(new ModeFilter(), F(), F(), free) && !new ModeFilter().PhotoVerifiedOnly, "off by default");
        // D526 (Q210.3 A): Available now, every tier. Available is already false for an ended status or another mode's (FactsAsync).
        Expect(!MatchPolicy.FilterAllows(new ModeFilter { AvailableNow = true }, F(), F(), free), "Available now leaves out people who aren't");
        Expect(MatchPolicy.FilterAllows(new ModeFilter { AvailableNow = true }, F(), F() with { Available = true }, free), "Available now keeps people who are (Free)");
        Expect(!new ModeFilter().AvailableNow && MatchPolicy.FilterAllows(new ModeFilter(), F(), F(), free), "Available now is off by default");
        Expect(MatchPolicy.Reciprocal("friends", F() with { Available = true }, F()), "availability is never a reciprocal fact");
        var adelaide = F(lat: -34.93, lon: 138.6);
        var gawler = F(lat: -34.6, lon: 138.74); // about 39 km away
        Expect(!MatchPolicy.FilterAllows(new ModeFilter { MaxDistanceKm = 20 }, adelaide, gawler, PlanTier.Plus), "Plus distance excludes");
        Expect(!MatchPolicy.FilterAllows(new ModeFilter { MaxDistanceKm = 20 }, adelaide, gawler, free), "D347: a Free 20 km filter (25 km band) excludes 39 km");
        Expect(MatchPolicy.FilterAllows(new ModeFilter { MaxDistanceKm = 50 }, adelaide, gawler, PlanTier.Plus), "within the distance");
        Expect(MatchPolicy.FilterAllows(new ModeFilter { MaxDistanceKm = 20 }, adelaide, gawler, PlanTier.Plus, distanceKnown: false), "D352: away (checked in or Traveller Search), the home-city distance filter doesn't apply");
        Expect(!MatchPolicy.FilterAllows(new ModeFilter { MaxDistanceKm = 50 }, adelaide, F(), PlanTier.Plus), "distance filter needs a home city");
        Expect(MatchPolicy.FilterAllows(new ModeFilter { MaxDistanceKm = 50 }, adelaide, gawler, PlanTier.Free), "D347: Free uses the distance filter too");
        Expect(!MatchPolicy.FilterAllows(new ModeFilter { MaxDistanceKm = 5 }, adelaide, gawler, PlanTier.Free), "D347: and it narrows Free results");
        var tanunda = F(lat: -34.5236, lon: 138.9592);
        Expect(MatchPolicy.FilterAllows(new ModeFilter { MaxDistanceKm = 250 }, adelaide, tanunda, PlanTier.Plus), "250 km on Plus reaches 56 km");
        Expect(!MatchPolicy.FilterAllows(new ModeFilter { MaxDistanceKm = 250 }, adelaide, tanunda, PlanTier.Free), "a lapsed 250 km filter applies as 50 km on Free");
        Expect(MatchPolicy.Shared(F(chips: Set(1, 2, 3)), F(chips: Set(2, 3, 4))) == 2, "shared chips rank");

        // Validation and Plus gating.
        var chips = Set(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11);
        Expect(MatchPolicy.Check(new ModeFilter { MinAge = 18, MaxAge = 40 }, chips, free) == FilterError.None, "valid ages");
        Expect(MatchPolicy.Check(new ModeFilter { MinAge = 17 }, chips, free) == FilterError.AgeRange, "under 18");
        Expect(MatchPolicy.Check(new ModeFilter { MinAge = 40, MaxAge = 30 }, chips, free) == FilterError.AgeRange, "inverted range");
        Expect(MatchPolicy.Check(new ModeFilter { RequiredChips = [C(1), C(2), C(3), C(4), C(5), C(6)] }, chips, free) == FilterError.TooManyChips, "six required");
        Expect(MatchPolicy.Check(new ModeFilter { ExcludedChips = [.. Set(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11)] }, chips, free) == FilterError.TooManyChips, "eleven excluded");
        Expect(MatchPolicy.Check(new ModeFilter { RequiredChips = [C(99)] }, chips, free) == FilterError.UnknownChip, "another mode's chip");
        Expect(MatchPolicy.Check(new ModeFilter { RequiredChips = [C(1)], ExcludedChips = [C(1)] }, chips, free) == FilterError.ChipBothWays, "required and excluded");
        foreach (var km in new[] { 5, 10, 25, 50 })
            Expect(MatchPolicy.Check(new ModeFilter { MaxDistanceKm = km }, chips, free) == FilterError.None, $"D347: Free may filter at {km} km");
        foreach (var km in new[] { 100, 250, 500 })
        {
            Expect(MatchPolicy.Check(new ModeFilter { MaxDistanceKm = km }, chips, free) == FilterError.PlusRequired, $"D347: {km} km is refused on Free");
            Expect(MatchPolicy.Check(new ModeFilter { MaxDistanceKm = km }, chips, PlanTier.Plus) == FilterError.None, $"D347: {km} km on Plus");
            Expect(MatchPolicy.Check(new ModeFilter { MaxDistanceKm = km }, chips, PlanTier.Premium) == FilterError.None, $"D347: {km} km on Premium");
        }
        Expect(MatchPolicy.Check(new ModeFilter { MaxDistanceKm = 51 }, chips, free) == FilterError.PlusRequired, "D347: a value snapping above 50 km is refused on Free, not lowered");
        Expect(MatchPolicy.Check(new ModeFilter { MaxDistanceKm = 250 }, chips, free, savedDistanceKm: 250) == FilterError.None, "D347: a lapsed member's unchanged saved distance still saves");
        Expect(MatchPolicy.Check(new ModeFilter { MaxDistanceKm = 100 }, chips, free, savedDistanceKm: 250) == FilterError.PlusRequired, "D347: but a new wider distance is refused");
        Expect(MatchPolicy.Check(new ModeFilter { Sort = ExploreSort.Compatibility }, chips, free) == FilterError.PlusRequired, "sorting needs Plus");
        Expect(MatchPolicy.Check(new ModeFilter { MaxDistanceKm = 10, Sort = ExploreSort.Compatibility }, chips, PlanTier.Plus) == FilterError.None, "Plus filters on Plus");
        Expect(MatchPolicy.Check(new ModeFilter { MaxDistanceKm = 501 }, chips, PlanTier.Plus) == FilterError.Distance, "distance limit");
        var genders = new HashSet<string> { "man", "woman", "non-binary", "another", "unsaid" };
        var orientations = new HashSet<string> { "straight", "gay" };
        Expect(MatchPolicy.Check(new MemberIdentity { GenderId = "woman", DatingShowMe = ["man"] }, genders, orientations) == FilterError.None, "valid identity");
        Expect(MatchPolicy.Check(new MemberIdentity { GenderId = "robot" }, genders, orientations) == FilterError.UnknownGender, "unknown gender");
        Expect(MatchPolicy.Check(new MemberIdentity { DatingShowMe = ["robot"] }, genders, orientations) == FilterError.UnknownGender, "unknown show me");
        Expect(MatchPolicy.Check(new MemberIdentity { DatingShowMe = ["unsaid"] }, genders, orientations) == FilterError.UnknownGender, "prefer not to say is never a show me value");
        Expect(MatchPolicy.Check(new MemberIdentity { GenderId = "unsaid", DatingShowMe = ["another"] }, genders, orientations) == FilterError.None, "but it's a valid gender choice");
        Expect(MatchPolicy.Check(new MemberIdentity { OrientationId = "robot" }, genders, orientations) == FilterError.UnknownGender, "unknown orientation");
        // Issue 389 (D382, Q181.6 A): a pronoun list plus Self-describe up to 50 characters.
        var pronouns = new HashSet<string> { "he-him", "she-her", "self", "unsaid" };
        Expect(MatchPolicy.Check(new MemberIdentity { PronounId = "self", Pronouns = new string('x', 50) }, genders, orientations, pronouns) == FilterError.None, "50 self-described characters");
        Expect(MatchPolicy.Check(new MemberIdentity { PronounId = "self", Pronouns = new string('x', 51) }, genders, orientations, pronouns) == FilterError.TextTooLong, "pronouns too long");
        Expect(MatchPolicy.Check(new MemberIdentity { PronounId = "self" }, genders, orientations, pronouns) == FilterError.UnknownGender, "Self-describe needs words");
        Expect(MatchPolicy.Check(new MemberIdentity { PronounId = "she-her", Pronouns = "xe" }, genders, orientations, pronouns) == FilterError.UnknownGender, "own words only with Self-describe");
        Expect(MatchPolicy.Check(new MemberIdentity { PronounId = "ze-zir" }, genders, orientations, pronouns) == FilterError.UnknownGender, "unknown pronoun option");
        var pronounOptions = new[] { new ProfileOption { Kind = "pronoun", Id = "he-him", Label = "He/Him" }, new ProfileOption { Kind = "pronoun", Id = "self", Label = "Self-describe" } };
        Expect(MatchPolicy.Pronoun(" he / him ", pronounOptions) == ("he-him", null), "free text that matches an option maps to it");
        Expect(MatchPolicy.Pronoun("xe/xem", pronounOptions) == ("self", "xe/xem") && MatchPolicy.Pronoun("  ", pronounOptions) == (null, null), "else Self-describe, words kept");
        Expect(new MemberIdentity().ShowPronouns, "Show my pronouns defaults on");
        // D382 (Q181.1 A): Trans man and Trans woman are genders; "Man" and "Woman" in show me include them.
        var withTrans = new HashSet<string>(genders) { "trans-man", "trans-woman" };
        Expect(MatchPolicy.Check(new MemberIdentity { GenderId = "trans-woman", DatingShowMe = ["man"] }, withTrans, orientations) == FilterError.None, "Trans woman is a gender");
        Expect(MatchPolicy.Check(new MemberIdentity { DatingShowMe = ["trans-man"] }, withTrans, orientations) == FilterError.UnknownGender, "but not a separate show me value");
        Expect(MatchPolicy.Reciprocal("dating", F(gender: "trans-man", showMe: ["woman"]), F(gender: "woman", showMe: ["man"])), "Man includes Trans man");
        Expect(MatchPolicy.Reciprocal("dating", F(gender: "trans-woman", showMe: ["man"]), F(gender: "man", showMe: ["woman"])), "Woman includes Trans woman");
        Expect(!MatchPolicy.Reciprocal("dating", F(gender: "trans-woman", showMe: ["man"]), F(gender: "man", showMe: ["non-binary"])), "and nothing else does");
        Expect(new MemberIdentity().ShowAge && new MemberIdentity().ShowGender && !new MemberIdentity().ShowOrientation, "defaults: age and gender shown, orientation not");

        // Visitor visibility.
        Expect(MatchPolicy.ShowsVisitor(VisitorVisibility.Both, true) && MatchPolicy.ShowsVisitor(VisitorVisibility.Both, false), "both");
        Expect(MatchPolicy.ShowsVisitor(VisitorVisibility.Current, true) && !MatchPolicy.ShowsVisitor(VisitorVisibility.Current, false), "current");
        Expect(!MatchPolicy.ShowsVisitor(VisitorVisibility.Upcoming, true) && MatchPolicy.ShowsVisitor(VisitorVisibility.Upcoming, false), "upcoming");
        Expect(!MatchPolicy.ShowsVisitor(VisitorVisibility.Neither, true) && !MatchPolicy.ShowsVisitor(VisitorVisibility.Neither, false), "neither");

        Console.WriteLine($"PASS: {checks} Matching cases (excluded chips both ways, a chip alone never excludes, Dating show me both ways and Dating-only, age range, any/all required chips, ID Verified only, D347 tiered distance (Free 5–50 km, paid 100–500 km, refused not lowered, lapsed capped at 50) and Plus sorting only on Plus, filter and identity validation, visitor visibility).");
    }
}
