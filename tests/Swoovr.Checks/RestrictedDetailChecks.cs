using System.Text.Json;
using System.Text.RegularExpressions;
using Swoovr.Api.Profiles;
using Swoovr.Domain;

/// <summary>
/// D473 (#663 part 1, notice 0.23): the expanded catalogue and the restricted-detail rules, without a database. Every
/// #663 §1, §3 and §4 field is present (the intimate section §2 is the next PR), ids stay stable, restricted details are
/// exactly the identity and background ones plus income, never filterable, compared or shown through the ordinary
/// path, consent is needed only for sensitive identity, the release flag hides them, values are sealed and bound to their
/// row, staff need Trust &amp; Safety, Legal or Admin, and the content-removal guard lists every free-text detail.
/// </summary>
static class RestrictedDetailChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Restricted detail check failed: " + what); checks++; }
        JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();
        var all = ProfileAttributes.All;

        // Every #663 §1, §3 and §4 field, by id (existing ids reused: no duplicates).
        var fields = new Dictionary<string, string[]>
        {
            ["physical"] = ["height", "weight", "body-type", "build", "complexion", "shoulders", "muscle-definition"],
            ["face-hair"] = ["eye-colour", "hair-colour", "natural-hair-colour", "hair-length", "hair-texture", "hairline", "facial-hair", "freckles"],
            ["style-expression"] = ["style", "presentation", "glasses", "makeup", "nails", "clothing-size", "shoe-size"],
            ["body-art"] = ["tattoos", "piercings", "body-hair", "body-modifications", "cosmetic-enhancements", "scars", "birthmarks", "stretch-marks"],
            ["background"] = ["ethnicity", "ethnicity-own-words", "nationality", "country-of-birth", "cultural-background", "cultural-traditions", "languages", "languages-native",
                "languages-learning", "religion", "religion-own-words", "spirituality", "spirituality-own-words"],
            ["work"] = ["education", "institution", "employment", "industry", "occupation", "employer", "income"],
        };
        foreach (var (category, ids) in fields)
            Expect(all.Where(a => a.Category == category).Select(a => a.Id).SequenceEqual(ids), "the #663 fields of " + category + ", in order");
        Expect(all.Where(a => fields.SelectMany(f => f.Value).Contains(a.Id)).All(a => a.Available), "all offered (restricted ones with the flag)");
        // Category order: the four appearance groups after prompts, then Identity & background, then Education & work further down.
        var order = ProfileAttributes.Categories.Select(c => c.Id).ToList();
        Expect(order.Take(5).SequenceEqual(["prompts", "physical", "face-hair", "style-expression", "body-art"]) && order.IndexOf("background") < order.IndexOf("work")
            && order.IndexOf("body-art") < order.IndexOf("background"), "category order");
        Expect(!order.Contains("appearance") && ProfileAttributes.AppearanceCategories.SequenceEqual(["physical", "face-hair", "style-expression", "body-art"]), "D457 Appearance split in four");
        // Saved D457/D482 values keep working: ids kept, a single body type or piercing reads as a list of one.
        foreach (var (detail, option) in new[] { ("body-type", "solid"), ("body-type", "slim"), ("piercings", "few"), ("tattoos", "few"), ("hair-colour", "dyed"), ("facial-hair", "none"),
            ("education", "school"), ("eye-colour", "hazel"), ("hair-length", "none") })
            Expect(ProfileAttributes.Shown(new ProfileAttributeValue { AttributeId = detail, Value = JsonSerializer.Serialize(option), Modes = ["dating"] }, "dating") is { Count: 1 },
                $"old value still shows: {detail}/{option}");
        Expect(ProfileAttributes.Normalised(ProfileAttributes.Find("body-type")!, "\"slim\"") == "[\"slim\"]" && ProfileAttributes.Normalised(ProfileAttributes.Find("smoking")!, "\"never\"") == "\"never\"",
            "a single answer reads as a list once the detail takes several");
        Expect(ProfileAttributes.Check("body-type", J("[\"solid\"]"), [], out _, out _, ["solid"]) == AttributeRefusal.None
            && ProfileAttributes.Check("body-type", J("[\"solid\"]"), [], out _, out _) == AttributeRefusal.InvalidValue, "a retired option is kept, never newly chosen");
        // Weight: kilograms, each viewer's units, round trips through pounds within a kilogram.
        Expect(ProfileAttributes.Weight(70) == "70 kg (154 lb)" && ProfileAttributes.Weight(70, MeasurementUnits.Imperial) == "154 lb" && ProfileAttributes.Weight(70, MeasurementUnits.Metric) == "70 kg", "weight units");
        Expect(Enumerable.Range(30, 271).All(kg => ProfileAttributes.Kilograms(ProfileAttributes.Pounds(kg)) == kg && Swoovr.Client.ProfileDetailText.Pounds(kg) == ProfileAttributes.Pounds(kg)), "kg survive pounds");
        // Income: bands with the currency stated, prefer not to say; never an exact number.
        Expect(ProfileAttributes.Find("income") is { Kind: AttributeKind.Single, Restriction: DetailRestriction.Income } income
            && income.Options.Select(o => o.Label).SequenceEqual(["Under AUD 30,000", "AUD 30,000–49,999", "AUD 50,000–74,999", "AUD 75,000–99,999", "AUD 100,000–149,999",
                "AUD 150,000–199,999", "AUD 200,000 or more", "Prefer not to say"]), "income bands in AUD");
        // Ethnicity: multi-select, self-identified, the #663 grouping, self-described and prefer not to say; nationality separate.
        var ethnicity = ProfileAttributes.Find("ethnicity")!;
        Expect(ethnicity.Kind == AttributeKind.Multi && ethnicity.MaxChoices >= 2 && ethnicity.Options.Count == 21 && ethnicity.Options.Any(o => o.Label == "Other / self-described")
            && ethnicity.Options[^1].Id == "prefer-not" && ethnicity.Options.Any(o => o.Label == "Mixed heritage"), "ethnicity options");
        Expect(ProfileAttributes.Find("nationality") is { Kind: AttributeKind.Multi } nationality && nationality.Options.Count == Countries.All.Count + 2
            && ProfileAttributes.Find("country-of-birth")!.Options.Count == Countries.All.Count + 1, "nationality and country of birth from one country list");
        Expect(Countries.All.Count > 230 && Countries.All.Select(c => c.Code).Distinct().Count() == Countries.All.Count && Countries.All.All(c => Regex.IsMatch(c.Code, "^[a-z]{2}$"))
            && Countries.All.Any(c => c.Code == "au" && c.Name == "Australia"), "ISO 3166 codes");
        // Religion and spiritual beliefs: distinct, with the options #663 names.
        foreach (var label in new[] { "No religion", "Atheist", "Agnostic", "Spiritual but not religious", "Other / self-described", "Prefer not to say" })
            Expect(ProfileAttributes.Find("religion")!.Options.Any(o => o.Label == label), "religion: " + label);
        Expect(ProfileAttributes.Find("spirituality") is { Label: "Spiritual beliefs" } && ProfileAttributes.Find("spirituality")!.Options.Count >= 6, "spiritual beliefs");

        // Restricted: exactly the identity and background details (not languages) and income.
        // (Part 2's intimate details are restricted too, with their own checks: IntimateDetailChecks.)
        var restricted = all.Where(a => a.Restricted && !a.Intimate).Select(a => a.Id).ToList();
        Expect(restricted.SequenceEqual(["ethnicity", "ethnicity-own-words", "nationality", "country-of-birth", "cultural-background", "cultural-traditions", "religion", "religion-own-words",
            "spirituality", "spirituality-own-words", "income"]), "the restricted details: " + string.Join(",", restricted));
        Expect(all.Where(a => a.Restricted).All(a => !a.Filterable && !a.Sensitive && a.Available), "restricted: never filterable");
        Expect(all.Where(a => RestrictedDetailConsents.CategoryOf(a) == RestrictedDetailConsents.SensitiveIdentity).Select(a => a.Id).SequenceEqual(restricted.Where(r => r != "income"))
            && RestrictedDetailConsents.Covered(RestrictedDetailConsents.SensitiveIdentity).SequenceEqual(restricted.Where(r => r != "income")), "identity consent for sensitive identity only");
        Expect(all.Where(a => a.Restricted && a.Kind == AttributeKind.Text).All(a => a.Max is >= 60 and <= 150), "self-descriptions are short");
        // The flag: off hides them from the catalogue and saving; on offers them.
        var off = ProfileAttributeEndpoints.Catalogue(false); var on = ProfileAttributeEndpoints.Catalogue(true);
        Expect(!off.Details.Any(d => restricted.Contains(d.Id)) && restricted.All(r => on.Details.Any(d => d.Id == r)), "flag off hides, on offers");
        Expect(on.Details.Where(d => d.Restricted is not null).Select(d => d.Restricted).Distinct().Order().SequenceEqual(["income", "sensitive-identity"]) && on.Details.Where(d => d.Restricted is not null).All(d => !d.Filterable),
            "the catalogue marks them");
        Expect(off.Categories.Any(c => c.Id == "background") && off.Details.Any(d => d.Id == "languages"), "languages stay in Identity & background with the flag off");
        Expect(ProfileAttributes.Check("ethnicity", J("[\"pacific\"]"), [], out _, out _) == AttributeRefusal.Unavailable
            && ProfileAttributes.Check("ethnicity", J("[\"pacific\"]"), [], out var canonical, out _, restrictedEnabled: true) == AttributeRefusal.None && canonical == "[\"pacific\"]", "saving needs the flag");
        Expect(ProfileAttributes.Check("religion-own-words", J("\"see www.example.com\""), [], out _, out _, restrictedEnabled: true) == AttributeRefusal.ContactDetails, "the contact rule applies");
        // Shown only through ShownRestricted, only with the flag, only where published.
        var value = new ProfileAttributeValue { AccountId = Guid.NewGuid(), AttributeId = "ethnicity", Value = "null", Modes = ["dating"], SealedValue = [1, 2, 3] };
        Expect(ProfileAttributes.Shown(value, "dating") is null && ProfileAttributes.Shown(new ProfileAttributeValue { AttributeId = "ethnicity", Value = "[\"pacific\"]", Modes = ["dating"] }, "dating") is null,
            "never through the ordinary path (profile versions, shared interests)");
        Expect(ProfileAttributes.ShownRestricted(value, "[\"pacific\"]", "dating", true)?.Single() == "Pacific Islander" && ProfileAttributes.ShownRestricted(value, "[\"pacific\"]", "dating", false) is null
            && ProfileAttributes.ShownRestricted(value, "[\"pacific\"]", "friends", true) is null, "published mode, flag on");
        Expect(ProfileAttributes.SharedInterests(value, value, "dating").Count == 0, "never compared");

        // Sealed at rest with the identity store keys, bound to the account and the detail.
        var key = new byte[32]; new Random(663).NextBytes(key);
        var keys = new Dictionary<byte, byte[]> { [1] = key };
        var sealer = new RestrictedDetails(true, keys);
        var account = Guid.NewGuid();
        var sealedValue = sealer.Seal(account, "religion", "\"buddhist\"");
        Expect(!System.Text.Encoding.UTF8.GetString(sealedValue).Contains("buddhist", StringComparison.OrdinalIgnoreCase) && sealedValue[0] == 1, "ciphertext, version 1");
        var row = new ProfileAttributeValue { AccountId = account, AttributeId = "religion", Value = "null", SealedValue = sealedValue };
        Expect(sealer.Open(row) == "\"buddhist\"" && sealer.Read(row) == "\"buddhist\"", "opens for its row");
        Expect(sealer.Open(new ProfileAttributeValue { AccountId = Guid.NewGuid(), AttributeId = "religion", SealedValue = sealedValue }) is null
            && sealer.Open(new ProfileAttributeValue { AccountId = account, AttributeId = "spirituality", SealedValue = sealedValue }) is null, "never for another member or detail");
        var tampered = (byte[])sealedValue.Clone(); tampered[^1] ^= 1;
        Expect(sealer.Open(new ProfileAttributeValue { AccountId = account, AttributeId = "religion", SealedValue = tampered }) is null
            && new RestrictedDetails(true, new Dictionary<byte, byte[]> { [2] = key }).Open(row) is null, "tampered or unknown version: unreadable");
        Expect(SecurityOperationsPolicy.Reseal(sealedValue, new Dictionary<byte, byte[]> { [1] = key, [2] = new byte[32] }, 2) is { } resealed
            && new RestrictedDetails(true, new Dictionary<byte, byte[]> { [2] = new byte[32] }).Open(row) is null
            && RestrictedDetailSeal.Open(account, "religion", new Dictionary<byte, byte[]> { [2] = new byte[32] }, resealed) == "\"buddhist\"", "keys rotate identity re-seals them");
        Expect(!new RestrictedDetails(true, new Dictionary<byte, byte[]>()).Sealable, "no key: nothing is saved");

        // Consent records: kept 24 months after they end, then due.
        var now = DateTimeOffset.Parse("2026-11-29T00:00:00Z");
        Expect(!RestrictedDetailConsents.Due(new() { GrantedAt = now }, now.AddYears(5)), "active consent is never due");
        Expect(!RestrictedDetailConsents.Due(new() { WithdrawnAt = now }, now.AddDays(729)) && RestrictedDetailConsents.Due(new() { WithdrawnAt = now }, now.AddDays(730)), "24 months after withdrawal");

        // Staff: Trust & Safety, Legal or Admin, with a recorded purpose; the access is a sensitive-access view.
        Expect(StaffAccessPolicy.CheckRequest(StaffAccessPolicy.RestrictedDetailsOpen, "Privacy request", r => r == AccountRole.TrustSafety) == AccessRefusal.None
            && StaffAccessPolicy.CheckRequest(StaffAccessPolicy.RestrictedDetailsOpen, "Privacy request", r => r == AccountRole.Legal) == AccessRefusal.None
            && StaffAccessPolicy.CheckRequest(StaffAccessPolicy.RestrictedDetailsOpen, "Privacy request", r => r == AccountRole.Admin) == AccessRefusal.None, "who may ask");
        Expect(StaffAccessPolicy.CheckRequest(StaffAccessPolicy.RestrictedDetailsOpen, "Privacy request", r => r == AccountRole.Support) == AccessRefusal.NotPermitted
            && StaffAccessPolicy.CheckRequest(StaffAccessPolicy.RestrictedDetailsOpen, " ", r => r == AccountRole.Legal) == AccessRefusal.PurposeRequired, "Support never; a purpose always");
        var someone = Guid.NewGuid();
        Expect(StaffAccessPolicy.Classify("POST", $"/api/admin/accounts/{someone}/restricted-details", 200) == ("restricted-details", someone.ToString(), "view")
            && StaffAccessPolicy.Classify("POST", $"/api/admin/accounts/{someone}/restricted-details", 403)?.Action == "refused", "logged as a sensitive view");
        Expect(Swoovr.Api.Accounts.AccountInspectionEndpoints.HistoryActions.Contains("restricted-details.opened"), "in the account's staff history");

        // Production: never before notice 0.23 is in force.
        Expect(!Swoovr.Contracts.PrivacyNoticeVersion.CoversRestrictedDetails("0.22, 28 November 2026", new(2026, 12, 1))
            && Swoovr.Contracts.PrivacyNoticeVersion.CoversRestrictedDetails("0.23, 29 November 2026", new(2026, 12, 1))
            && !Swoovr.Contracts.PrivacyNoticeVersion.CoversRestrictedDetails("0.23, 29 November 2026", new(2026, 11, 28)), "notice 0.23 gate");

        // The content-removal guard (RestrictedDetails migration) lists exactly the catalogue's free-text details.
        // Part 2 (IntimateDetails) regenerates it with the intimate free-text detail; the newest migration is the one in force.
        var migration = File.ReadAllText("src/Swoovr.Infrastructure/Persistence/Migrations/20261129130000_IntimateDetails.cs");
        var up = migration[..migration.IndexOf("protected override void Down", StringComparison.Ordinal)];
        var list = Regex.Match(up, @"NEW\.target IN \(([^)]*)\)\)").Groups[1].Value;
        var guarded = Regex.Matches(list, "'([a-z-]+)'").Select(m => m.Groups[1].Value).Order().ToList();
        Expect(guarded.SequenceEqual(all.Where(a => a.Kind == AttributeKind.Text).Select(a => a.Id).Order()), "the guard names every free-text detail: " + string.Join(",", guarded));
        Expect(all.Where(a => a.Kind == AttributeKind.Text).All(a => ContentRemovalPolicy.ValidTarget("profile-detail", null, null, a.Id)), "staff can remove each one");

        Console.WriteLine($"PASS: restricted profile details (#663, D473) ({checks}).");
    }
}
