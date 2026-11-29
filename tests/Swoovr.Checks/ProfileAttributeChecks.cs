using System.Text.Json;
using Swoovr.Domain;

/// <summary>
/// Issue 448 (owner decision 27 November 2026, D457): the profile detail catalogue and its rules. Stable unique ids,
/// sensitive categories unavailable, typed validation, canonical storage, per-mode publication (default unpublished,
/// Dating-only details never elsewhere), "Prefer not to say" distinct from unanswered, deprecated options kept but not
/// newly chosen, and nothing shown that isn't published in the viewer's mode.
/// </summary>
static class ProfileAttributeChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Profile detail check failed: " + what); checks++; }
        JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();
        AttributeRefusal Check(string id, string json, params string[] modes) => ProfileAttributes.Check(id, J(json), modes, out _, out _);

        // The catalogue: unique stable ids (≤ 32 characters, lowercase), known categories, unique option ids, sensible kinds.
        var all = ProfileAttributes.All;
        Expect(all.Select(a => a.Id).Distinct().Count() == all.Count, "unique detail ids");
        Expect(all.All(a => System.Text.RegularExpressions.Regex.IsMatch(a.Id, "^[a-z][a-z-]{0,31}$")), "ids fit the column and the BFF route");
        Expect(all.All(a => ProfileAttributes.Categories.Any(c => c.Id == a.Category)), "every detail has a category");
        Expect(all.All(a => a.Options.Select(o => o.Id).Distinct().Count() == a.Options.Count), "unique option ids per detail");
        Expect(all.Where(a => a.Available && a.Kind is AttributeKind.Single or AttributeKind.Multi).All(a => a.Options.Count >= 2), "choices to choose from");
        Expect(all.Where(a => a.Kind == AttributeKind.Measure).All(a => a.Min < a.Max && a.Unit is not null), "measures have a range and unit");
        Expect(all.All(a => a.Modes.Count > 0 && a.Modes.All(ProfileAttributes.AllModes.Contains)), "modes are real modes");
        // Sensitive categories (#448 §5) not in #663: listed, never available until reviewed.
        foreach (var id in new[] { "politics", "causes", "romantic-orientation", "accessibility" })
            Expect(ProfileAttributes.Find(id) is { Sensitive: true, Available: false }, "sensitive and unavailable: " + id);
        // D473: the #663 identity details are restricted (unavailable while the flag is off); weight is general appearance.
        Expect(Check("religion", "\"buddhist\"", "dating") == AttributeRefusal.Unavailable && Check("politics", "\"x\"") == AttributeRefusal.Unavailable, "can't be saved");
        Expect(Check("weight", "70", "dating") == AttributeRefusal.None && ProfileAttributes.Find("weight") is { Available: true, Restricted: false, Filterable: false, Unit: "kg" }, "weight: an ordinary measure");
        Expect(Check("nope", "\"x\"") == AttributeRefusal.Unknown, "unknown detail");
        // Dating-only details never leave Dating.
        foreach (var id in new[] { "relationship-status", "relationship-structure", "relationship-intentions", "wants-children", "dating-pace", "date-activities", "long-distance", "affection" })
            Expect(ProfileAttributes.Find(id)!.Modes.SequenceEqual(["dating"]), "Dating only: " + id);
        Expect(Check("relationship-status", "\"single\"", "friends") == AttributeRefusal.InvalidModes, "not publishable in Friends");

        // D482 (#679, #680): the owner's options, in the owner's order; "Not answered" is no row, never an option.
        Expect(ProfileAttributes.Version == 3, "catalogue version 3 for D473");
        var status = ProfileAttributes.Find("relationship-status")!;
        Expect(status.Options.Select(o => o.Label).SequenceEqual(["Single", "Dating", "In a relationship", "Engaged", "Married", "In a civil partnership",
            "In a de facto relationship", "Separated", "Divorced", "Widowed", "It's complicated", "On a relationship break", "Prefer not to say"]), "relationship status labels in order");
        Expect(status.Options.Select(o => o.Id).SequenceEqual(["single", "dating", "partnered", "engaged", "married", "civil-partnership", "de-facto",
            "separated", "divorced", "widowed", "complicated", "on-a-break", "prefer-not"]), "relationship status ids in order");
        var style = ProfileAttributes.Find("relationship-structure")!;
        Expect(style.Label == "Relationship style" && style.Options.Select(o => o.Label).SequenceEqual(["Monogamous", "Open relationship", "Consensually non-monogamous (CNM)",
            "Polyamorous", "Swinging", "Relationship anarchy", "Exploring", "Still figuring it out", "Prefer not to say"]), "relationship style labels in order");
        Expect(style.Options.Select(o => o.Id).SequenceEqual(["monogamous", "open", "cnm", "polyamorous", "swinging", "relationship-anarchy", "exploring", "figuring-out", "prefer-not"]),
            "relationship style ids in order");
        Expect(!status.Options.Concat(style.Options).Any(o => o.Id.Length == 0 || o.Label.Contains("Not answered", StringComparison.Ordinal) || o.Deprecated), "Not answered is never stored; nothing retired");
        // Saved values with the version-1 ids still validate and show.
        foreach (var (detail, option, label) in new[] { ("relationship-status", "single", "Single"), ("relationship-status", "separated", "Separated"),
            ("relationship-status", "divorced", "Divorced"), ("relationship-status", "widowed", "Widowed"), ("relationship-status", "partnered", "In a relationship"),
            ("relationship-status", "prefer-not", "Prefer not to say"), ("relationship-structure", "monogamous", "Monogamous"), ("relationship-structure", "open", "Open relationship"),
            ("relationship-structure", "polyamorous", "Polyamorous"), ("relationship-structure", "figuring-out", "Still figuring it out"), ("relationship-structure", "prefer-not", "Prefer not to say") })
        {
            Expect(Check(detail, JsonSerializer.Serialize(option), "dating") == AttributeRefusal.None, $"old id still valid: {detail}/{option}");
            var old = new ProfileAttributeValue { AttributeId = detail, Value = JsonSerializer.Serialize(option), Modes = ["dating"], CatalogueVersion = 1 };
            Expect(ProfileAttributes.Shown(old, "dating")?.Single() == label, $"version-1 value shows: {detail}/{option}");
        }
        Expect(ProfileAttributes.Shown(new ProfileAttributeValue { AttributeId = "relationship-status", Value = "\"complicated\"", Modes = ["dating"] }, "dating")?.Single() == "It's complicated", "apostrophe label");
        Expect(ProfileAttributes.Shown(new ProfileAttributeValue { AttributeId = "relationship-status", Value = "\"gone\"", Modes = ["dating"] }, "dating") is null, "unknown ids dropped on show");

        // D472/D482: Filterable only for available choice and yes/no details; never free text, sensitive, retired or (by default) measures.
        Expect(all.Where(a => a.Filterable).All(a => a.Available && !a.Sensitive && !a.Deprecated && a.Kind is AttributeKind.Single or AttributeKind.Multi or AttributeKind.Boolean),
            "Filterable never sensitive, text, measure or retired");
        Expect(all.Where(a => a.Kind is AttributeKind.Text or AttributeKind.Measure || a.Sensitive || a.Deprecated).All(a => !a.Filterable), "excluded kinds never filterable");
        Expect(!style.Filterable && status.Filterable, "relationship style isn't filterable (DEFAULT); status is");
        Expect(all.Where(a => a.Available && !a.Restricted && a.Kind is AttributeKind.Single or AttributeKind.Multi or AttributeKind.Boolean).Where(a => !a.Filterable).Select(a => a.Id).Order()
            .SequenceEqual(new[] { "relationship-structure", "complexion", "cosmetic-enhancements", "scars", "stretch-marks", "languages-native" }.Order()),
            "held back from filters: relationship style and the D473 DEFAULTs only");
        var listed = Swoovr.Api.Profiles.ProfileAttributeEndpoints.Catalogue();
        Expect(listed.Version == 3 && !listed.Details.Single(d => d.Id == "relationship-structure").Filterable
            && listed.Details.Single(d => d.Id == "relationship-status").Filterable && !listed.Details.Single(d => d.Id == "height").Filterable, "catalogue API exposes filterable");

        // Values: typed and canonical.
        Expect(ProfileAttributes.Check("smoking", J("\"never\""), [], out var c1, out var m1) == AttributeRefusal.None && c1 == "\"never\"" && m1.Count == 0, "saved unpublished by default");
        Expect(Check("smoking", "\"prefer-not\"", "dating") == AttributeRefusal.None, "Prefer not to say is an answer");
        Expect(Check("smoking", "\"daily\"") == AttributeRefusal.InvalidValue && Check("smoking", "[\"never\"]") == AttributeRefusal.InvalidValue && Check("smoking", "1") == AttributeRefusal.InvalidValue, "single: one known option");
        Expect(ProfileAttributes.Check("interests", J("[\"travel\",\"hiking\"]"), ["friends", "dating"], out var c2, out var m2) == AttributeRefusal.None
            && c2 == "[\"hiking\",\"travel\"]" && m2.SequenceEqual(["dating", "friends"]), "multi: catalogue order, modes in mode order");
        Expect(Check("interests", "[]") == AttributeRefusal.InvalidValue && Check("interests", "[\"hiking\",\"hiking\"]") == AttributeRefusal.InvalidValue, "multi: one or more, no repeats");
        Expect(Check("interests", JsonSerializer.Serialize(ProfileAttributes.Find("interests")!.Options.Take(ProfileAttributes.MaxMulti + 1).Select(o => o.Id))) == AttributeRefusal.InvalidValue, "multi: at most the limit");
        Expect(Check("style", "[\"casual\",\"classic\",\"sporty\",\"creative\"]") == AttributeRefusal.InvalidValue, "style: at most 3");
        Expect(Check("chat-first", "true") == AttributeRefusal.None && Check("chat-first", "\"yes\"") == AttributeRefusal.InvalidValue, "yes/no");
        Expect(Check("height", "178") == AttributeRefusal.None && Check("height", "119") == AttributeRefusal.InvalidValue && Check("height", "231") == AttributeRefusal.InvalidValue && Check("height", "178.5") == AttributeRefusal.InvalidValue, "height: whole centimetres 120–230");
        Expect(Check("smoking", "\"never\"", "dating", "dating") == AttributeRefusal.InvalidModes && Check("smoking", "\"never\"", "nowhere") == AttributeRefusal.InvalidModes, "modes: known, once each");
        Expect(Check("interests", "[\"hiking\"]", "business") == AttributeRefusal.None && Check("smoking", "\"never\"", "business") == AttributeRefusal.InvalidModes, "Business only for details meant for it");

        // Shown only where published, with labels.
        var height = new ProfileAttributeValue { AttributeId = "height", Value = "178", Modes = ["dating"] };
        Expect(ProfileAttributes.Shown(height, "dating")?.Single() == "178 cm (5′10″)" && ProfileAttributes.Shown(height, "friends") is null, "published in Dating only");
        var unpublished = new ProfileAttributeValue { AttributeId = "smoking", Value = "\"never\"", Modes = [] };
        Expect(ProfileAttributes.AllModes.All(m => ProfileAttributes.Shown(unpublished, m) is null), "saved but unpublished: never shown");
        var sensitive = new ProfileAttributeValue { AttributeId = "religion", Value = "\"x\"", Modes = ["dating"] };
        Expect(ProfileAttributes.Shown(sensitive, "dating") is null, "a stored sensitive value is never shown");
        var wrongMode = new ProfileAttributeValue { AttributeId = "relationship-status", Value = "\"single\"", Modes = ["friends", "dating"] };
        Expect(ProfileAttributes.Shown(wrongMode, "friends") is null && ProfileAttributes.Shown(wrongMode, "dating")?.Single() == "Single", "a Dating-only value never shows elsewhere, even if stored");
        Expect(ProfileAttributes.Shown(new ProfileAttributeValue { AttributeId = "interests", Value = "[\"hiking\",\"gone\"]", Modes = ["friends"] }, "friends")!.SequenceEqual(["Hiking"]), "unknown option ids dropped");
        Expect(ProfileAttributes.Shown(new ProfileAttributeValue { AttributeId = "chat-first", Value = "true", Modes = ["friends"] }, "friends")!.Single() == "Yes", "yes/no label");
        Expect(ProfileAttributes.OptionIds("not json").Count == 0, "bad JSON reads as nothing");
        Expect(ProfileAttributes.Height(152) == "152 cm (5′0″)" && ProfileAttributes.Height(200) == "200 cm (6′7″)", "height in both units");
        // D468 (#644): the viewer's units; entering feet and inches round-trips through the stored whole centimetres.
        Expect(ProfileAttributes.Height(178, MeasurementUnits.Metric) == "178 cm" && ProfileAttributes.Height(178, MeasurementUnits.Imperial) == "5′10″", "one unit for the viewer");
        Expect(ProfileAttributes.Shown(height, "dating", MeasurementUnits.Imperial)?.Single() == "5′10″", "shown in the viewer's units");
        Expect(MeasurementUnits.Valid("metric") && MeasurementUnits.Valid("imperial") && !MeasurementUnits.Valid("feet") && !MeasurementUnits.Valid(null), "two units only");
        var roundTrip = true;
        for (var ft = 4; ft <= 7; ft++) for (var inch = 0; inch < 12; inch++)
        {
            var cm = Swoovr.Client.ProfileDetailText.Centimetres(ft, inch);
            if (cm is < 120 or > 230) continue;
            roundTrip &= Swoovr.Client.ProfileDetailText.FeetInches(cm) == (ft, inch) && ProfileAttributes.Centimetres(ft, inch) == cm && ProfileAttributes.Height(cm, MeasurementUnits.Imperial) == $"{ft}′{inch}″";
        }
        Expect(roundTrip, "feet and inches survive the round trip through centimetres");

        // Issue 452 (D459): "You both like…": both chose it and both published interests in this mode; labels, no score.
        ProfileAttributeValue I(string json, params string[] modes) => new() { AttributeId = "interests", Value = json, Modes = [.. modes] };
        Expect(ProfileAttributes.SharedInterests(I("[\"hiking\",\"travel\",\"coffee\"]", "friends"), I("[\"travel\",\"hiking\",\"gym\"]", "friends"), "friends").SequenceEqual(["Hiking", "Travel"]), "the overlap, in catalogue order");
        Expect(ProfileAttributes.SharedInterests(I("[\"hiking\"]"), I("[\"hiking\"]", "friends"), "friends").Count == 0, "the viewer hasn't published theirs: nothing");
        Expect(ProfileAttributes.SharedInterests(I("[\"hiking\"]", "friends"), I("[\"hiking\"]", "dating"), "friends").Count == 0, "the person hasn't published theirs in this mode: nothing");
        Expect(ProfileAttributes.SharedInterests(I("[\"hiking\"]", "friends"), null, "friends").Count == 0 && ProfileAttributes.SharedInterests(I("[\"hiking\"]", "friends"), I("[\"gym\"]", "friends"), "friends").Count == 0, "no overlap: nothing");
        Expect(ProfileAttributes.SharedInterests(new() { AttributeId = "smoking", Value = "\"never\"", Modes = ["friends"] }, new() { AttributeId = "smoking", Value = "\"never\"", Modes = ["friends"] }, "friends").Count == 0, "interests only, never another detail");
        // Issue 638 (D462): every category has one card; Astrology and anything unknown go to More details.
        foreach (var (category, _) in ProfileAttributes.Categories)
            Expect(Swoovr.Client.ProfileDetailText.Sections.Any(s => s.Id == Swoovr.Client.ProfileDetailText.SectionFor(category)), "a card for " + category);
        Expect(new[] { "physical", "face-hair", "style-expression", "body-art" }.All(c => Swoovr.Client.ProfileDetailText.SectionFor(c) == "appearance")
            && Swoovr.Client.ProfileDetailText.AppearanceGroups.SequenceEqual(ProfileAttributes.AppearanceCategories), "D473: one Appearance card for the four groups");
        Expect(Swoovr.Client.ProfileDetailText.SectionFor("astrology") == "more" && Swoovr.Client.ProfileDetailText.SectionFor("beliefs") == "more" && Swoovr.Client.ProfileDetailText.SectionFor("something-new") == "more"
            && Swoovr.Client.ProfileDetailText.SectionFor("interests") == "interests" && Swoovr.Client.ProfileDetailText.SectionFor("more") == "more", "More details collects the rest");
        Expect(Swoovr.Client.ProfileDetailText.Sections.Select(s => s.Id).Distinct().Count() == Swoovr.Client.ProfileDetailText.Sections.Count, "each card once");
        Expect(Swoovr.Client.ProfileDetailText.SectionFor("prompts") == "prompts" && Swoovr.Client.ProfileDetailText.Sections[0].Id == "prompts", "prompts have their own first card (D464)");
        Expect(Swoovr.Client.ProfileDetailText.LookingFor(["Long-term relationship", "Dating"], ["dating", "Marriage"]).SequenceEqual(["Long-term relationship", "Dating", "Marriage"]), "Looking for: each label once");
        Expect(Swoovr.Client.ProfileDetailText.BothLike(["Hiking"]) == "You both like hiking" && Swoovr.Client.ProfileDetailText.BothLike(["Hiking", "Travel"]) == "You both like hiking and travel"
            && Swoovr.Client.ProfileDetailText.BothLike(["Coffee", "TV", "Travel"]) == "You both like coffee, TV and travel", "wording");

        // D463: free-text details. Trimmed, within their length, no control characters or contact details; shown as written.
        var texts = all.Where(a => a.Kind == AttributeKind.Text && a.Category != "prompts").ToList();
        Expect(texts.Select(a => a.Id).Order().SequenceEqual(new[] { "communication-boundaries", "deal-breakers", "favourite-films", "favourite-music", "favourite-tv", "ideal-first-date", "occupation",
            "ethnicity-own-words", "cultural-background", "cultural-traditions", "religion-own-words", "spirituality-own-words", "institution", "employer", "intimate-piercing-details" }.Order()), "the free-text details");
        Expect(texts.All(a => a.Available && a.Max is > 0 and <= 200 && a.Options.Count == 0), "free text: a length, no options");
        // D464 (#450): twelve prompts, free text up to 300 characters, each in sensible modes; Business prompts only there.
        var prompts = all.Where(a => a.Category == "prompts").ToList();
        Expect(prompts.Count == 12 && prompts.All(a => a.Kind == AttributeKind.Text && a.Available && a.Max == ProfileAttributes.PromptMax && a.Id.StartsWith("prompt-")), "the prompt catalogue");
        Expect(ProfileAttributes.MaxPrompts == 3 && ProfileAttributes.Categories[0].Id == "prompts", "three answers; prompts first");
        Expect(prompts.Where(a => a.Modes.Contains("business")).All(a => a.Modes.SequenceEqual(["business"]) || a.Modes.SequenceEqual(ProfileAttributes.AllModes)), "Business prompts are for Business");
        Expect(Check("prompt-green-flag", "\"Kindness\"", "friends") == AttributeRefusal.InvalidModes && Check("prompt-green-flag", "\"Kindness\"", "dating") == AttributeRefusal.None, "a Dating prompt stays in Dating");
        Expect(ContentRemovalPolicy.ValidTarget("profile-detail", null, null, "prompt-advice"), "a prompt answer can be removed by staff");
        Expect(ProfileAttributes.Find("ideal-first-date")!.Modes.SequenceEqual(["dating"]) && ProfileAttributes.Find("deal-breakers")!.Modes.SequenceEqual(["dating"]), "dating answers stay in Dating");
        Expect(ProfileAttributes.Check("occupation", J("\"  Nurse  \""), ["friends"], out var t1, out _) == AttributeRefusal.None && t1 == "\"Nurse\"", "trimmed and stored as a string");
        Expect(ProfileAttributes.Check("deal-breakers", J("\"Smoking\\r\\n\\r\\n\\r\\nRudeness\""), [], out var t2, out _) == AttributeRefusal.None && t2 == "\"Smoking\\n\\nRudeness\"", "line breaks kept, at most one blank line");
        Expect(Check("occupation", JsonSerializer.Serialize(new string('a', 61))) == AttributeRefusal.InvalidValue && Check("occupation", "\"   \"") == AttributeRefusal.InvalidValue, "too long or blank");
        Expect(Check("occupation", "\"Nurse\\u0007\"") == AttributeRefusal.InvalidValue && Check("occupation", "42") == AttributeRefusal.InvalidValue, "control characters or not text");
        foreach (var contact in new[] { "Text me on 0412 345 678", "me@example.com", "see www.example.com", "find me @fictional_handle" })
            Expect(Check("favourite-music", JsonSerializer.Serialize(contact)) == AttributeRefusal.ContactDetails, "contact details refused: " + contact);
        var job = new ProfileAttributeValue { AttributeId = "occupation", Value = "\"Nurse\"", Modes = ["friends"] };
        Expect(ProfileAttributes.Shown(job, "friends")?.Single() == "Nurse" && ProfileAttributes.Shown(job, "dating") is null, "free text shown where published");
        var someone = Guid.NewGuid();
        Expect(ProfileAttributes.TextSourceId(someone, "occupation") == ProfileAttributes.TextSourceId(someone, "occupation")
            && ProfileAttributes.TextSourceId(someone, "occupation") != ProfileAttributes.TextSourceId(someone, "favourite-tv")
            && ProfileAttributes.TextSourceId(someone, "occupation") != ProfileAttributes.TextSourceId(Guid.NewGuid(), "occupation"), "one stable review source per member and detail");
        // D463 (#569): photo captions.
        Expect(PhotoCaptionPolicy.Clean("  Sunset   at  the beach ") == "Sunset at the beach" && PhotoCaptionPolicy.Clean("  ") is null, "caption: one tidy line");
        Expect(PhotoCaptionPolicy.Check(new string('a', 150)) == PictureTextError.None && PhotoCaptionPolicy.Check(new string('a', 151)) == PictureTextError.TooLong, "caption: 150 characters");
        Expect(PhotoCaptionPolicy.Check("dm me on insta @fictional_handle") == PictureTextError.ContactDetails, "caption: no contact details");
        // D463: content removal names exactly one free-text detail or one photo; no other field takes a target.
        Expect(ContentRemovalPolicy.ValidTarget("profile-detail", null, null, "occupation") && !ContentRemovalPolicy.ValidTarget("profile-detail", null, null, "smoking")
            && !ContentRemovalPolicy.ValidTarget("profile-detail", null, null, null) && !ContentRemovalPolicy.ValidTarget("profile-detail", "dating", null, "occupation"), "profile-detail: a free-text detail only");
        var photo = Guid.NewGuid().ToString("D");
        Expect(ContentRemovalPolicy.ValidTarget("photo-caption", null, null, photo) && !ContentRemovalPolicy.ValidTarget("photo-caption", null, null, Guid.Empty.ToString("D"))
            && !ContentRemovalPolicy.ValidTarget("photo-caption", null, null, "not-a-photo") && !ContentRemovalPolicy.ValidTarget("photo-caption", null, null, photo.ToUpperInvariant()), "photo-caption: one photo id");
        Expect(!ContentRemovalPolicy.ValidTarget("about", null, null, "occupation") && !ContentRemovalPolicy.ValidTarget("message", null, Guid.NewGuid(), photo), "no target on other fields");

        Console.WriteLine($"PASS: profile details (#448, D457) ({checks}).");
    }
}
