using Swoovr.Domain;

/// <summary>
/// D472 (#682): Must have and Must not have on profile details. Saved answers count whether or not they're published; an
/// unanswered detail and "Prefer not to say" never exclude; any of the options within a criterion, all criteria together;
/// at most five; only Filterable details available in the mode (never text, measures, sensitive, restricted or relationship
/// style); stale criteria ignored; the order of the people kept never changes.
/// </summary>
static class DetailFilterChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Detail filter check failed: " + what); checks++; }
        DetailCriterion Must(string detail, params string[] options) => new(detail, DetailFilterPolicy.Must, options);
        DetailCriterion Not(string detail, params string[] options) => new(detail, DetailFilterPolicy.MustNot, options);
        Dictionary<string, string> A(params (string Detail, string Json)[] answers) => answers.ToDictionary(a => a.Detail, a => a.Json);
        bool Allows(IReadOnlyList<DetailCriterion> criteria, Dictionary<string, string> answers, string mode = "friends") => DetailFilterPolicy.Allows(criteria, answers, mode);

        // The answer is read whatever its publication: the policy only sees the stored value (published or hidden).
        var hidden = new ProfileAttributeValue { AttributeId = "smoking", Value = "\"often\"", Modes = [] };
        var published = new ProfileAttributeValue { AttributeId = "smoking", Value = "\"often\"", Modes = ["friends"] };
        Expect(ProfileAttributes.Shown(hidden, "friends") is null && ProfileAttributes.Shown(published, "friends") is not null, "fixture: one hidden, one shown");
        Expect(!Allows([Not("smoking", "often")], A(("smoking", hidden.Value))) && !Allows([Not("smoking", "often")], A(("smoking", published.Value))),
            "a hidden answer filters exactly like a published one");
        Expect(Allows([Must("smoking", "never")], A(("smoking", "\"never\""))) && !Allows([Must("smoking", "never")], A(("smoking", "\"often\""))), "must have: kept and left out");
        // Unanswered and Prefer not to say never exclude (DEFAULT), under Must have and Must not have alike.
        Expect(Allows([Must("smoking", "never")], A()) && Allows([Not("smoking", "often")], A()), "unanswered never excludes");
        Expect(Allows([Must("smoking", "never")], A(("smoking", "\"prefer-not\""))) && Allows([Not("smoking", "often")], A(("smoking", "\"prefer-not\""))),
            "prefer not to say counts as no answer");
        // Removed: no row, so eligibility goes at once (answers are read at query time).
        var answers = A(("smoking", "\"often\""));
        Expect(!Allows([Not("smoking", "often")], answers), "before removal");
        answers.Remove("smoking");
        Expect(Allows([Not("smoking", "often")], answers), "removing the answer removes its eligibility");
        // Any of within a criterion; AND across criteria; must not on any one.
        Expect(Allows([Must("smoking", "never", "sometimes")], A(("smoking", "\"sometimes\""))), "any of the options");
        Expect(Allows([Must("pets", "dog", "cat")], A(("pets", "[\"cat\",\"fish\"]"))) && !Allows([Must("pets", "dog")], A(("pets", "[\"cat\",\"fish\"]"))), "multi-choice: any of");
        Expect(!Allows([Not("pets", "dog", "bird")], A(("pets", "[\"cat\",\"dog\"]"))) && Allows([Not("pets", "bird")], A(("pets", "[\"cat\",\"dog\"]"))), "must not: any one excludes");
        Expect(!Allows([Must("smoking", "never"), Must("exercise", "daily")], A(("smoking", "\"never\""), ("exercise", "\"often\""))), "criteria AND together");
        Expect(Allows([Must("smoking", "never"), Must("exercise", "daily")], A(("smoking", "\"never\""), ("exercise", "\"daily\""))), "both criteria met");
        Expect(Allows([Must("smoking", "never"), Must("exercise", "daily")], A(("smoking", "\"never\""))), "one unanswered criterion doesn't exclude");
        Expect(Allows([Must("pets", "dog"), Not("pets", "cat")], A(("pets", "[\"dog\"]"))) && !Allows([Must("pets", "dog"), Not("pets", "cat")], A(("pets", "[\"dog\",\"cat\"]"))),
            "must and must not on one detail");
        // Yes/no details use yes and no.
        Expect(DetailFilterPolicy.Options(ProfileAttributes.Find("chat-first")!).SequenceEqual(["yes", "no"]), "yes/no options");
        Expect(Allows([Must("chat-first", "yes")], A(("chat-first", "true"))) && !Allows([Must("chat-first", "yes")], A(("chat-first", "false"))), "yes/no must have");
        // A sealed (restricted) value's plain column is JSON null: never an answer.
        Expect(DetailFilterPolicy.AnswerOptions(ProfileAttributes.Find("smoking")!, "null").Count == 0, "a sealed value is no answer");

        // Validation: eligible details in the mode only, valid options, the cap, no duplicates or overlaps.
        Expect(DetailFilterPolicy.Check([Must("smoking", "sometimes", "never")], "friends", out var clean) == DetailFilterError.None
            && clean.Single().Options.SequenceEqual(["never", "sometimes"]), "clean: catalogue order");
        Expect(DetailFilterPolicy.Check([Must("smoking", "never"), Must("vaping", "never"), Must("alcohol", "never"), Must("exercise", "daily"), Must("diet", "vegan")], "friends", out _) == DetailFilterError.None,
            "five criteria allowed");
        Expect(DetailFilterPolicy.Check([Must("smoking", "never"), Must("vaping", "never"), Must("alcohol", "never"), Must("exercise", "daily"), Must("diet", "vegan"), Must("sleep", "night-owl")], "friends", out _)
            == DetailFilterError.TooMany, "the cap of five (combination inference)");
        Expect(DetailFilterPolicy.MaxCriteria == 5, "the cap is five (DEFAULT)");
        foreach (var refused in new[] { "relationship-structure", "height", "weight", "deal-breakers", "prompt-ask-me", "ethnicity", "religion", "income", "nationality", "accessibility",
                     "romantic-orientation", "complexion", "languages-native", "nonexistent" })
        {
            var d = ProfileAttributes.Find(refused);
            var option = d is null || d.Options.Count == 0 ? "x" : d.Options[0].Id;
            Expect(DetailFilterPolicy.Check([Must(refused, option)], "dating", out _) == DetailFilterError.Ineligible, $"{refused} refused");
            Expect(!DetailFilterPolicy.Eligible(d, "dating") && !DetailFilterPolicy.Eligible(d, "friends"), $"{refused} not eligible");
        }
        Expect(ProfileAttributes.All.Where(d => d.Restricted || d.Sensitive || d.Kind is AttributeKind.Text or AttributeKind.Measure).All(d => ProfileAttributes.AllModes.All(m => !DetailFilterPolicy.Eligible(d, m))),
            "no restricted, sensitive, text or measure detail is ever eligible");
        Expect(DetailFilterPolicy.Check([Must("relationship-status", "single")], "dating", out _) == DetailFilterError.None
            && DetailFilterPolicy.Check([Must("relationship-status", "single")], "friends", out _) == DetailFilterError.Ineligible, "a Dating-only detail only in Dating");
        Expect(DetailFilterPolicy.Check([Must("smoking", "prefer-not")], "friends", out _) == DetailFilterError.InvalidOptions, "prefer not to say isn't a filter option");
        Expect(DetailFilterPolicy.Check([Must("body-type", "solid")], "friends", out _) == DetailFilterError.InvalidOptions, "retired options aren't filter options");
        Expect(DetailFilterPolicy.Check([Must("smoking")], "friends", out _) == DetailFilterError.InvalidOptions, "no options refused");
        Expect(DetailFilterPolicy.Check([Must("smoking", "never", "never")], "friends", out _) == DetailFilterError.InvalidOptions, "repeated option refused");
        Expect(DetailFilterPolicy.Check([new DetailCriterion("smoking", "maybe", ["never"])], "friends", out _) == DetailFilterError.Ineligible, "unknown rule refused");
        Expect(DetailFilterPolicy.Check([Must("smoking", "never"), Must("smoking", "sometimes")], "friends", out _) == DetailFilterError.Duplicate, "one must per detail");
        Expect(DetailFilterPolicy.Check([Must("smoking", "never"), Not("smoking", "never")], "friends", out _) == DetailFilterError.Overlap, "never the same option in both");

        // Catalogue changes: a criterion no longer usable is ignored, and dropped when saved again.
        var stale = new List<DetailCriterion> { Must("relationship-structure", "open"), Must("smoking", "never", "retired-option"), Must("height", "x"), Must("pets", "dog") };
        var usable = DetailFilterPolicy.Usable(stale, "friends");
        Expect(usable.Count == 2 && usable[0].Detail == "smoking" && usable[0].Options.SequenceEqual(["never"]) && usable[1].Detail == "pets", "stale criteria and options dropped");
        Expect(Allows([Must("relationship-structure", "open")], A(("relationship-structure", "\"monogamous\"")), "dating"), "an ineligible saved criterion never excludes");
        Expect(DetailFilterPolicy.Parse(DetailFilterPolicy.Serialize(usable)).Select(c => (c.Detail, c.Mode, string.Join(",", c.Options))).SequenceEqual(usable.Select(c => (c.Detail, c.Mode, string.Join(",", c.Options)))),
            "stored form round-trips");
        Expect(DetailFilterPolicy.Serialize([Not("smoking", "often")]) == "[{\"detail\":\"smoking\",\"mode\":\"mustNot\",\"options\":[\"often\"]}]", "stored shape");
        Expect(DetailFilterPolicy.Parse("not json").Count == 0 && DetailFilterPolicy.Parse(null).Count == 0 && DetailFilterPolicy.Parse("[]").Count == 0, "unreadable is none");

        // Order unchanged: filtering only removes people; the rest keep their order (no ranking, boost or suppression).
        var people = Enumerable.Range(0, 12).Select(i => (Id: i, Answers: i % 3 == 0 ? A(("smoking", "\"often\"")) : i % 3 == 1 ? A(("smoking", "\"never\"")) : A())).ToList();
        var kept = people.Where(p => Allows([Not("smoking", "often")], p.Answers)).Select(p => p.Id).ToList();
        Expect(kept.SequenceEqual(people.Select(p => p.Id).Where(i => i % 3 != 0)), "the order of the people kept is unchanged");
        Expect(people.Where(p => Allows([], p.Answers)).Count() == people.Count, "no criteria keep everyone");

        // Eligible list: only Filterable details allowed in the mode, and every option list leaves out Prefer not to say.
        Expect(DetailFilterPolicy.EligibleDetails("business").All(d => d.Filterable && d.Modes.Contains("business"))
            && DetailFilterPolicy.EligibleDetails("dating").Any(d => d.Id == "relationship-status") && !DetailFilterPolicy.EligibleDetails("dating").Any(d => d.Id == "relationship-structure"),
            "eligible details per mode");
        Expect(ProfileAttributes.AllModes.SelectMany(DetailFilterPolicy.EligibleDetails).All(d => !DetailFilterPolicy.Options(d).Contains("prefer-not")), "prefer not to say is never offered");
        Console.WriteLine($"PASS: {checks} detail filter checks (D472).");
    }
}
