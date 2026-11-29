using System.Text.Json;
using Swoovr.Api.Profiles;
using Swoovr.Domain;

/// <summary>
/// D473 part 2 (#663 §2, notice 0.23), without a database: the Intimate characteristics catalogue (every #663 §2 field,
/// clear measurement definitions, Not applicable and Prefer not to say), offered alike to everyone (no inference), Dating
/// only, restricted as Intimate, never filterable, compared or shown through the ordinary or restricted paths, behind their
/// own flag; their own consent scope; the eligibility rule for every viewer (ID Verified both ways under D480, the viewer's
/// opt-in, restrictions, bots, Dating only, connections only); units; and the not-consent sentence.
/// </summary>
static class IntimateDetailChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Intimate detail check failed: " + what); checks++; }
        JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();
        var all = ProfileAttributes.All;
        string[] ids = ["penis-length", "penis-girth", "circumcision", "cup-size", "band-size", "chest", "waist", "hips", "buttocks", "pubic-hair", "intimate-piercings", "intimate-piercing-details"];

        // Catalogue: its own locked category after the general appearance groups and before Identity & background.
        var order = ProfileAttributes.Categories.Select(c => c.Id).ToList();
        Expect(ProfileAttributes.Categories.Single(c => c.Id == "intimate").Label == "Intimate characteristics" && order.IndexOf("intimate") == order.IndexOf("body-art") + 1
            && order.IndexOf("intimate") < order.IndexOf("background") && !ProfileAttributes.AppearanceCategories.Contains("intimate"), "a separate category after general appearance");
        Expect(all.Where(a => a.Category == "intimate").Select(a => a.Id).SequenceEqual(ids), "every #663 §2 field, in order");
        Expect(all.Where(a => a.Intimate).Select(a => a.Id).SequenceEqual(ids), "intimate means exactly these");
        foreach (var d in all.Where(a => a.Intimate))
        {
            Expect(d is { Restriction: DetailRestriction.Intimate, Restricted: true, Available: true, Sensitive: false, Deprecated: false } && d.Modes.SequenceEqual(["dating"]), "Dating only and restricted: " + d.Id);
            Expect(!d.Filterable && d.Unfilterable, "never filterable: " + d.Id);
            Expect(!d.AvailableWith(false) && !d.AvailableWith(true) && !d.AvailableWith(true, false) && d.AvailableWith(false, true) && d.AvailableWith(true, true), "their own flag: " + d.Id);
        }
        // Measures: whole centimetres with sensible ranges and clear definitions.
        foreach (var (id, min, max) in new[] { ("penis-length", 5, 30), ("penis-girth", 5, 25), ("band-size", 55, 130), ("chest", 60, 180), ("waist", 40, 180), ("hips", 60, 180) })
            Expect(ProfileAttributes.Find(id) is { Kind: AttributeKind.Measure, Unit: ProfileAttributes.BodyUnit } m && m.Min == min && m.Max == max && m.Help is { Length: > 10 }, "measure " + id);
        Expect(ProfileAttributes.Find("penis-length")!.Help!.Contains("erect") && ProfileAttributes.Find("penis-length")!.Help!.Contains("along the top")
            && ProfileAttributes.Find("penis-girth")!.Help!.Contains("circumference"), "penis length and girth definitions");
        Expect(ProfileAttributes.Find("cup-size")!.Help!.Contains("band") && ProfileAttributes.Find("cup-size")!.Help!.Contains("isn't a measurement")
            && ProfileAttributes.Find("band-size")!.Label.Contains("underbust"), "cup alone is not absolute; band is the underbust");
        string[] Options(string id) => ProfileAttributes.Find(id)!.Options.Select(o => o.Id).ToArray();
        Expect(Options("circumcision").SequenceEqual(["circumcised", "uncircumcised", "other", "not-applicable", "prefer-not"]), "circumcision options");
        Expect(Options("cup-size").SequenceEqual(["aa", "a", "b", "c", "d", "dd", "e", "f", "ff", "g", "gg", "h", "hh", "j", "jj", "k", "not-applicable", "prefer-not"]), "cup sizes AA to K");
        Expect(Options("buttocks").SequenceEqual(["flat", "average", "rounded", "prominent", "prefer-not"]), "buttocks shape");
        Expect(Options("pubic-hair").SequenceEqual(["natural", "trimmed", "partly-shaved", "shaved", "prefer-not"]), "pubic hair");
        Expect(Options("intimate-piercings").SequenceEqual(["none", "one", "multiple", "prefer-not"]), "intimate piercings");
        Expect(ProfileAttributes.Find("intimate-piercing-details") is { Kind: AttributeKind.Text, Max: 100 }, "piercing details: short, screened free text");
        // Units (D468): whole centimetres, shown in each viewer's units; an imperial entry round-trips to the same centimetre.
        Expect(ProfileAttributes.Length(15) == "15 cm (5.9 in)" && ProfileAttributes.Length(15, MeasurementUnits.Metric) == "15 cm" && ProfileAttributes.Length(15, MeasurementUnits.Imperial) == "5.9 in",
            "length units");
        Expect(Enumerable.Range(5, 176).All(cm => ProfileAttributes.CentimetresFromInches(ProfileAttributes.Inches(cm)) == cm
            && Swoovr.Client.ProfileDetailText.CentimetresFromInches(Swoovr.Client.ProfileDetailText.Inches(cm)) == cm && Swoovr.Client.ProfileDetailText.Inches(cm) == ProfileAttributes.Inches(cm)),
            "centimetres survive inches");

        // No anatomy inference: the catalogue takes no member at all (only the two release flags), so everyone is offered every field.
        Expect(typeof(ProfileAttributeEndpoints).GetMethod(nameof(ProfileAttributeEndpoints.Catalogue))!.GetParameters().All(p => p.ParameterType == typeof(bool)), "the catalogue knows nothing about the member");
        var off = ProfileAttributeEndpoints.Catalogue(true, false); var on = ProfileAttributeEndpoints.Catalogue(false, true);
        Expect(!off.Details.Any(d => ids.Contains(d.Id)) && !off.Categories.Any(c => c.Id == "intimate"), "flag off: not offered (the restricted flag doesn't open them)");
        Expect(ids.All(i => on.Details.Any(d => d.Id == i && d.Restricted == "intimate" && !d.Filterable && d.Modes.SequenceEqual(["dating"]))) && on.Categories.Any(c => c.Id == "intimate")
            && !on.Details.Any(d => d.Restricted is "sensitive-identity" or "income"), "flag on: offered, marked intimate; the identity flag stays separate");

        // Saving: the intimate flag, Dating only, the ranges, the contact rule.
        Expect(ProfileAttributes.Check("cup-size", J("\"c\""), [], out _, out _, restrictedEnabled: true) == AttributeRefusal.Unavailable
            && ProfileAttributes.Check("cup-size", J("\"c\""), [], out var canonical, out _, intimateEnabled: true) == AttributeRefusal.None && canonical == "\"c\"", "saving needs the intimate flag");
        foreach (var mode in new[] { "friends", "activities", "business" })
            Expect(ProfileAttributes.Check("penis-length", J("15"), [mode], out _, out _, intimateEnabled: true) == AttributeRefusal.InvalidModes, "never published in " + mode);
        Expect(ProfileAttributes.Check("penis-length", J("15"), ["dating"], out _, out var modes, intimateEnabled: true) == AttributeRefusal.None && modes.SequenceEqual(["dating"]), "Dating accepted");
        Expect(ProfileAttributes.Check("penis-length", J("31"), [], out _, out _, intimateEnabled: true) == AttributeRefusal.InvalidValue
            && ProfileAttributes.Check("waist", J("39"), [], out _, out _, intimateEnabled: true) == AttributeRefusal.InvalidValue
            && ProfileAttributes.Check("hips", J("1.5"), [], out _, out _, intimateEnabled: true) == AttributeRefusal.InvalidValue, "out of range or not whole: refused");
        Expect(ProfileAttributes.Check("intimate-piercing-details", J("\"find me at www.example.com\""), [], out _, out _, intimateEnabled: true) == AttributeRefusal.ContactDetails, "the contact rule applies");

        // Showing: never through the ordinary path or the restricted one; only ShownIntimate with an eligible audience, in Dating.
        var value = new ProfileAttributeValue { AccountId = Guid.NewGuid(), AttributeId = "cup-size", Value = "null", Modes = ["dating"], SealedValue = [1, 2, 3], ConnectionsOnly = false };
        Expect(ProfileAttributes.Shown(value, "dating") is null && ProfileAttributes.Shown(new ProfileAttributeValue { AttributeId = "cup-size", Value = "\"c\"", Modes = ["dating"] }, "dating") is null,
            "never through the ordinary path (profile versions, shared interests)");
        Expect(ProfileAttributes.ShownRestricted(value, "\"c\"", "dating", true) is null, "never through the restricted path");
        Expect(ProfileAttributes.ShownIntimate(value, "\"c\"", "dating", null) is null, "no audience, nothing");
        Expect(ProfileAttributes.ShownIntimate(value, "\"c\"", "dating", new(false))?.Single() == "C" && ProfileAttributes.ShownIntimate(value, "\"c\"", "friends", new(true)) is null,
            "an eligible audience in Dating only");
        var connectionsOnly = new ProfileAttributeValue { AttributeId = "penis-length", Value = "null", Modes = ["dating"], SealedValue = [1], ConnectionsOnly = true };
        Expect(ProfileAttributes.ShownIntimate(connectionsOnly, "15", "dating", new(false)) is null && ProfileAttributes.ShownIntimate(connectionsOnly, "15", "dating", new(true), MeasurementUnits.Metric)?.Single() == "15 cm",
            "connections only: only for a Dating connection");
        Expect(ProfileAttributes.ShownIntimate(value.WithModes([]), "\"c\"", "dating", new(true)) is null, "unpublished: nobody");

        // Consent: its own scope, separate from sensitive identity (withdrawing one never touches the other's details).
        Expect(all.Where(a => a.Intimate).All(a => RestrictedDetailConsents.CategoryOf(a) == RestrictedDetailConsents.Intimate && RestrictedDetailConsents.NeedsConsent(a))
            && RestrictedDetailConsents.Covered(RestrictedDetailConsents.Intimate).SequenceEqual(ids)
            && !RestrictedDetailConsents.Covered(RestrictedDetailConsents.SensitiveIdentity).Intersect(ids).Any(), "intimate consent covers exactly the intimate details");

        // Who may see them (every rule, each on its own).
        MemberProfile Member(bool verified = true, DobCheck dob = DobCheck.None, NameCheck name = NameCheck.None, bool show = true, bool bot = false) => new()
            { AccountId = Guid.NewGuid(), IdStatus = verified ? VerificationStatus.Verified : VerificationStatus.NotStarted, DobCheck = dob, NameCheck = name, ShowIntimateDetails = show, Bot = bot };
        var none = Enforcement.None;
        var restricted = new Enforcement(false, false, false, false, true, Restricted: true);
        var suspended = new Enforcement(true, false, true, true, true);
        IntimateAudience? A(MemberProfile viewer, MemberProfile publisher, bool enabled = true, bool dating = true, Enforcement? ve = null, Enforcement? pe = null, bool connected = false) =>
            IntimateDetailPolicy.Audience(enabled, dating, viewer, ve ?? none, publisher, pe ?? none, connected);
        Expect(A(Member(), Member()) is { Connected: false } && A(Member(), Member(), connected: true) is { Connected: true }, "both ID Verified, opted in: shown (connected or not)");
        Expect(A(Member(), Member(), enabled: false) is null, "flag off");
        Expect(A(Member(), Member(), dating: false) is null, "not shown in Dating (a Friends or Business viewer gets nothing)");
        Expect(A(Member(), Member(verified: false)) is null, "publisher not ID Verified");
        Expect(A(Member(), Member(dob: DobCheck.ManualReview)) is null && A(Member(), Member(name: NameCheck.CorrectionNeeded)) is null, "publisher's ID under review (D480)");
        Expect(A(Member(verified: false), Member()) is null, "viewer not ID Verified");
        Expect(A(Member(dob: DobCheck.CorrectionNeeded), Member()) is null && A(Member(name: NameCheck.ManualReview), Member()) is null, "viewer's ID under review (D480)");
        Expect(A(Member(show: false), Member()) is null, "viewer not opted in");
        Expect(A(Member(), Member(), ve: restricted) is null && A(Member(), Member(), pe: restricted) is null && A(Member(), Member(), pe: suspended) is null, "restrictions override");
        Expect(A(Member(bot: true), Member()) is null && A(Member(), Member(bot: true)) is null, "never bots");
        var self = Member();
        Expect(A(self, self) is null, "never through the viewer path for oneself");
        Expect(!IntimateDetailPolicy.ShowsToViewer(Member(verified: false)) && IntimateDetailPolicy.ShowsToViewer(Member()) && !IntimateDetailPolicy.ShowsToViewer(Member(show: false)),
            "the opt-in counts only while ID Verified");
        // The not-consent sentence, the same on the server and the web.
        Expect(IntimateDetailPolicy.NotConsent == Swoovr.Client.ProfileDetailText.IntimateNotConsent
            && IntimateDetailPolicy.NotConsent == "Viewing these details is not consent to sexual contact, explicit messages or images.", "not-consent wording");
        Expect(Swoovr.Client.ProfileDetailText.Sections.Any(s => s is { Id: "intimate", Icon: "lock" }) && Swoovr.Client.ProfileDetailText.SectionFor("intimate") == "intimate",
            "its own profile card with a lock");

        Console.WriteLine($"PASS: intimate profile details (#663 §2, D473 part 2) ({checks}).");
    }

    private static ProfileAttributeValue WithModes(this ProfileAttributeValue value, List<string> modes) =>
        new() { AccountId = value.AccountId, AttributeId = value.AttributeId, Value = value.Value, Modes = modes, SealedValue = value.SealedValue, ConnectionsOnly = value.ConnectionsOnly };
}
