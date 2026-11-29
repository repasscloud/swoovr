using System.Text.Json;

namespace Swoovr.Domain;

/// <summary>D468 (#644): a member's measurement units. Values are always stored metric; each viewer reads their own.</summary>
public static class MeasurementUnits
{
    public const string Metric = "metric", Imperial = "imperial";
    public static bool Valid(string? units) => units is Metric or Imperial;
}

/// <summary>How an attribute's value is shaped. Text (D463) is a short free-text answer, screened like About me.</summary>
public enum AttributeKind { Single, Multi, Boolean, Measure, Text }

/// <summary>
/// D473 (#663): how a detail is protected beyond the D457 rules. SensitiveIdentity details can reveal racial or ethnic
/// origin, religious or philosophical beliefs or citizenship: they need the member's express consent before the first save
/// (restricted_detail_consents), and withdrawing it removes them all. Income bands are restricted without that consent.
/// Every restricted detail is encrypted at rest, private by default (saved unpublished; the editor's "All" never publishes
/// it), never filterable or compared, never in Explore, routine profile versions, logs, audit details or analytics, opened
/// by staff only with a recorded reason, and off unless `Profiles:RestrictedDetails:Enabled`.
/// D473 part 2 (#663 §2): Intimate details have every one of those protections, their own consent ("intimate") and their
/// own release flag (`Profiles:IntimateDetails:Enabled`), and more (<see cref="IntimateDetailPolicy"/>): Dating only, ID
/// Verified to add and to show them, an ID Verified viewer who opted in, optionally connections only per detail, and never
/// through the ordinary path, so nothing but the profile view (after its own eligibility check) can show one.
/// </summary>
public enum DetailRestriction { None, SensitiveIdentity, Income, Intimate }

/// <summary>One selectable option: a stable id (never shown) and its English label (a localisation key later).</summary>
public sealed record AttributeOption(string Id, string Label, bool Deprecated = false);

/// <summary>
/// One optional profile detail in the catalogue (#448, D457). Ids are stable and never reused; labels can change. Modes are
/// the discovery modes the detail may be published in (Dating-only details never leave Dating). Sensitive details
/// (politics, causes, romantic orientation, accessibility) are listed so their ids are reserved, but stay unavailable until
/// their privacy review, consent and notice wording are done (owner, #448 §5): they can't be saved or shown. Restricted
/// details (D473) are available only while the server's release flag is on.
/// </summary>
public sealed record AttributeDefinition(string Id, string Category, string Label, AttributeKind Kind, IReadOnlyList<AttributeOption> Options,
    IReadOnlyList<string> Modes, bool Sensitive = false, int MaxChoices = 1, int? Min = null, int? Max = null, string? Unit = null, bool Deprecated = false,
    bool Unfilterable = false, DetailRestriction Restriction = DetailRestriction.None, string? Help = null)
{
    /// <summary>Whether the catalogue offers it at all (a restricted detail also needs the release flag: <see cref="AvailableWith"/>).</summary>
    public bool Available => !Sensitive && !Deprecated;

    /// <summary>D473: a restricted detail (sensitive identity or income).</summary>
    public bool Restricted => Restriction != DetailRestriction.None;

    /// <summary>D473 part 2: an intimate detail (#663 §2).</summary>
    public bool Intimate => Restriction == DetailRestriction.Intimate;

    /// <summary>
    /// D473: whether members can save, publish and read it now, given the server's restricted-details flag, and (part 2)
    /// the separate intimate-details flag for intimate details.
    /// </summary>
    public bool AvailableWith(bool restrictedEnabled, bool intimateEnabled = false) => Available && Restriction switch
    {
        DetailRestriction.None => true,
        DetailRestriction.Intimate => intimateEnabled,
        _ => restrictedEnabled,
    };

    /// <summary>
    /// D472/D482: whether Explore detail filters may use it. Only available single-choice, multiple-choice and yes/no details
    /// qualify: never free text, sensitive, restricted (D473) or retired details, and measures stay out by default.
    /// <see cref="Unfilterable"/> keeps out a choice detail that reveals sex life, health or a similar trait (relationship
    /// style, complexion and the like, DEFAULTs).
    /// </summary>
    public bool Filterable => Available && !Restricted && !Unfilterable && Kind is AttributeKind.Single or AttributeKind.Multi or AttributeKind.Boolean;
}

/// <summary>A member's saved value and where it's published. Nothing is published until the member chooses a mode.</summary>
public sealed class ProfileAttributeValue
{
    public Guid AccountId { get; set; }
    public string AttributeId { get; set; } = "";
    /// <summary>The value as JSON: an option id, a list of option ids, true/false, or a whole number in the canonical unit.</summary>
    public string Value { get; set; } = "";
    /// <summary>The discovery modes it's published in (empty: saved, not shown to anyone).</summary>
    public List<string> Modes { get; set; } = [];
    public int CatalogueVersion { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>D463: for a free-text detail, the text-review revision of the current text (TextHarmQueue); null otherwise.</summary>
    public Guid? TextRevision { get; set; }
    /// <summary>
    /// D473 part 2 (#663 §2): an intimate detail shown only to members connected with its owner in Dating. On from the first
    /// save (DEFAULT, the more private choice); the owner can turn it off per detail. Always false for any other detail
    /// (the database checks it is false unless the value is sealed).
    /// </summary>
    public bool ConnectionsOnly { get; set; }
    /// <summary>
    /// D473: a restricted detail's value, sealed with the identity store keys and bound to the account and detail
    /// (RestrictedDetailSeal). Its <see cref="Value"/> is then the JSON literal null, so nothing that reads values in the
    /// ordinary way (filters, snapshots, shared interests) can ever see it.
    /// </summary>
    public byte[]? SealedValue { get; set; }
}

/// <summary>Why a value can't be saved. ContactDetails (D463): a free-text answer with a phone number, email, link or handle.</summary>
public enum AttributeRefusal { None, Unknown, Unavailable, InvalidValue, InvalidModes, ContactDetails }

/// <summary>
/// D473 (#663 §3, notice 0.23): a member's express consent to collecting their sensitive identity and background details.
/// Granted in its own dialog (never preselected, separate from the notice acknowledgement and explicit-media consent),
/// recorded with the notice version it was given under. Withdrawing it (or closing the account) removes every such detail
/// at once; this minimal record, which holds no detail value, is kept at most 24 months after that and then deleted.
/// </summary>
public sealed class RestrictedDetailConsent
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    /// <summary>The consent's scope: <see cref="RestrictedDetailConsents.SensitiveIdentity"/> or (part 2) <see cref="RestrictedDetailConsents.Intimate"/>.</summary>
    public string Category { get; set; } = "";
    public DateTimeOffset GrantedAt { get; set; }
    public string NoticeVersion { get; set; } = "";
    public DateTimeOffset? WithdrawnAt { get; set; }
    /// <summary>"withdrawn" (the member), "account-closed" or "feature-removed" (a migration rolled back); null while active.</summary>
    public string? WithdrawnReason { get; set; }
}

/// <summary>
/// D473: consent scopes, retention and the rule for which details need consent. Part 2: intimate details have their own
/// consent ("intimate"), given and withdrawn separately from sensitive identity (and from explicit media, D466).
/// </summary>
public static class RestrictedDetailConsents
{
    public const string SensitiveIdentity = "sensitive-identity", Intimate = "intimate";
    public const string Withdrawn = "withdrawn", AccountClosed = "account-closed";
    /// <summary>Notice 0.23: minimal consent and withdrawal records are kept at most 24 months after withdrawal or account closure.</summary>
    public static readonly TimeSpan RecordRetention = TimeSpan.FromDays(730);
    /// <summary>The consent a detail needs before it's saved, or null (income and ordinary details need none).</summary>
    public static string? CategoryOf(AttributeDefinition definition) => definition.Restriction switch
    {
        DetailRestriction.SensitiveIdentity => SensitiveIdentity,
        DetailRestriction.Intimate => Intimate,
        _ => null,
    };
    public static bool NeedsConsent(AttributeDefinition definition) => CategoryOf(definition) is not null;
    /// <summary>The details one consent covers (withdrawing it removes exactly these).</summary>
    public static IReadOnlyList<string> Covered(string category) => ProfileAttributes.All.Where(a => CategoryOf(a) == category).Select(a => a.Id).ToList();
    public static bool Due(RestrictedDetailConsent consent, DateTimeOffset now) => consent.WithdrawnAt is { } ended && ended + RecordRetention <= now;
}

/// <summary>
/// Issue 448 (owner decision, 27 November 2026; D457): optional, typed profile details. Every detail is optional, stored
/// once and published per mode (default unpublished), shown only where the member published it and the viewer can see that
/// mode. Details never feed discovery ranking, compatibility or any score (#448 §14); only Filterable details may feed Explore filters (D472), and sensitive categories are
/// unavailable until reviewed (§5). An unanswered detail has no row; "Prefer not to say" is an answer.
/// </summary>
public static class ProfileAttributes
{
    /// <summary>Raised when options or details change; stored with each value so older answers stay readable.</summary>
    public const int Version = 3;
    public const int MaxMulti = 12;
    /// <summary>D464 (#450): at most this many prompts answered, each up to PromptMax characters.</summary>
    public const int MaxPrompts = 3, PromptMax = 300;
    public static readonly IReadOnlyList<string> AllModes = ["dating", "friends", "activities", "business"];
    private static readonly IReadOnlyList<string> Social = ["dating", "friends", "activities"];
    private static readonly IReadOnlyList<string> DatingOnly = ["dating"];

    private static AttributeOption O(string id, string label) => new(id, label);
    private static readonly AttributeOption PreferNot = O("prefer-not", "Prefer not to say");
    private static List<AttributeOption> L(params (string Id, string Label)[] options) => options.Select(o => O(o.Id, o.Label)).ToList();
    private static List<AttributeOption> WithPreferNot(params (string Id, string Label)[] options) => [.. L(options), PreferNot];
    private static readonly List<AttributeOption> Frequency = WithPreferNot(("never", "Never"), ("sometimes", "Sometimes"), ("often", "Often"));
    private static readonly List<AttributeOption> YesNo = [];

    private static AttributeDefinition Single(string id, string category, string label, IReadOnlyList<string> modes, List<AttributeOption> options, bool sensitive = false) =>
        new(id, category, label, AttributeKind.Single, options, modes, sensitive);
    private static AttributeDefinition Multi(string id, string category, string label, IReadOnlyList<string> modes, List<AttributeOption> options, int max = MaxMulti, bool sensitive = false) =>
        new(id, category, label, AttributeKind.Multi, options, modes, sensitive, max);
    private static AttributeDefinition Flag(string id, string category, string label, IReadOnlyList<string> modes) => new(id, category, label, AttributeKind.Boolean, YesNo, modes);
    /// <summary>D463: a short free-text answer of up to <paramref name="max"/> characters (Max is the length, not a number).</summary>
    private static AttributeDefinition FreeText(string id, string category, string label, IReadOnlyList<string> modes, int max) =>
        new(id, category, label, AttributeKind.Text, [], modes, Max: max);
    /// <summary>
    /// D473 part 2 (#663 §2): one intimate detail. Dating only, restricted as Intimate, never filterable. Offered to every
    /// member alike: nothing about anatomy is inferred from gender, orientation, photos or documents (each member chooses
    /// what applies, or Not applicable).
    /// </summary>
    private static AttributeDefinition Intimate(AttributeDefinition definition, string? help = null) =>
        definition with { Restriction = DetailRestriction.Intimate, Unfilterable = true, Help = help };
    /// <summary>D473 part 2: a body measurement in whole centimetres, shown in each viewer's units (D468).</summary>
    private static AttributeDefinition BodyMeasure(string id, string label, int min, int max) =>
        new(id, "intimate", label, AttributeKind.Measure, [], DatingOnly, Min: min, Max: max, Unit: BodyUnit);
    /// <summary>D473 part 2: the unit of an intimate body measurement (whole centimetres; "15 cm (5.9 in)").</summary>
    public const string BodyUnit = "cm-body";
    private static readonly AttributeOption NotApplicable = O("not-applicable", "Not applicable");

    /// <summary>D473: "None", "Some", "Prefer not to say" (scars, birthmarks and the like).</summary>
    private static List<AttributeOption> NoneSome() => WithPreferNot(("none", "None"), ("some", "Some"));

    /// <summary>
    /// Categories in display order, with their headings. D473 (#663): the D457 Appearance category is split into the four
    /// general appearance groups, then (part 2) the separate, locked Intimate characteristics, Culture and languages is Identity &amp;
    /// background, and Education &amp; work stays further down, after them.
    /// </summary>
    public static readonly IReadOnlyList<(string Id, string Label)> Categories =
    [
        ("prompts", "Prompts"), ("physical", "Physical characteristics"), ("face-hair", "Face & hair"), ("style-expression", "Style & expression"),
        ("body-art", "Body art & grooming"), ("intimate", "Intimate characteristics"), ("lifestyle", "Lifestyle"), ("family", "Family and home"), ("relationships", "Relationships and dating"),
        ("personality", "Personality"), ("interests", "Interests"), ("background", "Identity & background"), ("work", "Education & work"),
        ("beliefs", "Beliefs and values"), ("astrology", "Astrology"), ("communication", "Communication"), ("availability", "Availability"),
        ("accessibility", "Accessibility"),
    ];

    /// <summary>D473: the four general appearance groups (one Appearance card on the profile, D462).</summary>
    public static readonly IReadOnlyList<string> AppearanceCategories = ["physical", "face-hair", "style-expression", "body-art"];

    private static readonly List<AttributeOption> Languages = L(("en", "English"), ("zh", "Mandarin"), ("yue", "Cantonese"), ("ar", "Arabic"), ("vi", "Vietnamese"),
        ("it", "Italian"), ("el", "Greek"), ("hi", "Hindi"), ("pa", "Punjabi"), ("es", "Spanish"), ("tl", "Tagalog"), ("fr", "French"), ("de", "German"),
        ("ja", "Japanese"), ("ko", "Korean"), ("id", "Indonesian"), ("pt", "Portuguese"), ("ru", "Russian"), ("ta", "Tamil"), ("ur", "Urdu"), ("ne", "Nepali"),
        ("th", "Thai"), ("fa", "Persian"), ("tr", "Turkish"), ("auslan", "Auslan"), ("other", "Another language"));

    private static readonly List<AttributeOption> Interests = L(("hiking", "Hiking"), ("running", "Running"), ("cycling", "Cycling"), ("swimming", "Swimming"),
        ("gym", "Gym"), ("yoga", "Yoga"), ("surfing", "Surfing"), ("climbing", "Climbing"), ("team-sport", "Team sport"), ("watching-sport", "Watching sport"),
        ("camping", "Camping"), ("gardening", "Gardening"), ("cooking", "Cooking"), ("baking", "Baking"), ("coffee", "Coffee"), ("wine", "Wine"),
        ("food", "Eating out"), ("travel", "Travel"), ("photography", "Photography"), ("art", "Art"), ("design", "Design"), ("music", "Music"),
        ("live-music", "Live music"), ("dancing", "Dancing"), ("theatre", "Theatre"), ("film", "Film"), ("tv", "TV"), ("reading", "Reading"),
        ("writing", "Writing"), ("podcasts", "Podcasts"), ("gaming", "Gaming"), ("board-games", "Board games"), ("technology", "Technology"),
        ("science", "Science"), ("history", "History"), ("languages", "Learning languages"), ("volunteering", "Volunteering"), ("animals", "Animals"),
        ("fashion", "Fashion"), ("diy", "DIY"), ("cars", "Cars"), ("meditation", "Meditation"), ("beach", "The beach"), ("markets", "Markets"));

    /// <summary>
    /// D473 (#663 §3): self-identified ethnicity, using #663's illustrative grouping (DEFAULT, open to review against the
    /// Australian Standard Classification of Cultural and Ethnic Groups). Several can be chosen without a "mixed" label.
    /// </summary>
    private static readonly List<AttributeOption> Ethnicities = WithPreferNot(("aboriginal", "Aboriginal Australian"), ("torres-strait", "Torres Strait Islander"),
        ("pacific", "Pacific Islander"), ("northern-european", "Northern European"), ("western-european", "Western European"), ("southern-european", "Southern European"),
        ("eastern-european", "Eastern European"), ("south-eastern-european", "South-Eastern European"), ("east-asian", "East Asian"), ("south-east-asian", "South-East Asian"),
        ("south-asian", "South Asian"), ("central-asian", "Central Asian"), ("middle-eastern", "Middle Eastern"), ("north-african", "North African"),
        ("sub-saharan-african", "Sub-Saharan African"), ("caribbean", "Caribbean"), ("latin-american", "Latin American"),
        ("indigenous-americas", "Indigenous peoples of the Americas"), ("mixed", "Mixed heritage"), ("other", "Other / self-described"));

    private static List<AttributeOption> CountryOptions(params (string Id, string Label)[] extra) =>
        [.. Countries.All.Select(c => O(c.Code, c.Name)), .. L(extra), PreferNot];

    /// <summary>D473 (#663 §4): annual gross personal income, in bands with the currency stated (AUD for the Australian launch).</summary>
    private static readonly List<AttributeOption> IncomeBands = WithPreferNot(("under-30k", "Under AUD 30,000"), ("30k-49k", "AUD 30,000–49,999"),
        ("50k-74k", "AUD 50,000–74,999"), ("75k-99k", "AUD 75,000–99,999"), ("100k-149k", "AUD 100,000–149,999"), ("150k-199k", "AUD 150,000–199,999"),
        ("200k-plus", "AUD 200,000 or more"));

    private static readonly List<AttributeOption> NaturalHairColours = WithPreferNot(("black", "Black"), ("brown", "Brown"), ("blonde", "Blonde"), ("red", "Red"),
        ("grey", "Grey or white"), ("other", "Other"));

    /// <summary>The catalogue, in display order within each category.</summary>
    public static readonly IReadOnlyList<AttributeDefinition> All =
    [
        // D464 (#450): prompts, free-text answers screened like About me; a member answers at most MaxPrompts of them.
        FreeText("prompt-weekend", "prompts", "A perfect weekend looks like…", Social, PromptMax),
        FreeText("prompt-looking-for", "prompts", "I'm looking for someone who…", DatingOnly, PromptMax),
        FreeText("prompt-green-flag", "prompts", "A green flag for me is…", DatingOnly, PromptMax),
        FreeText("prompt-ask-me", "prompts", "Ask me about…", AllModes, PromptMax),
        FreeText("prompt-advice", "prompts", "The best advice I've been given…", AllModes, PromptMax),
        FreeText("prompt-learning", "prompts", "Right now I'm learning…", AllModes, PromptMax),
        FreeText("prompt-pleasures", "prompts", "My simple pleasures…", Social, PromptMax),
        FreeText("prompt-together", "prompts", "Let's do this together…", Social, PromptMax),
        FreeText("prompt-friends-say", "prompts", "My friends would describe me as…", Social, PromptMax),
        FreeText("prompt-debate", "prompts", "An opinion I'll happily debate…", Social, PromptMax),
        FreeText("prompt-best-at", "prompts", "At work, I'm best at…", ["business"], PromptMax),
        FreeText("prompt-collaborate", "prompts", "I'd love to collaborate on…", ["business"], PromptMax),
        // D473 (#663 §1): general appearance in four groups (identity details — age, gender, pronouns, orientation — stay in
        // their own model, D138). Existing ids and saved values are kept; nothing here is inferred from photos or identity.
        // Physical characteristics. Height and weight are stored metric and shown in each viewer's units (D468).
        new("height", "physical", "Height", AttributeKind.Measure, [], AllModes, Min: 120, Max: 230, Unit: "cm"),
        new("weight", "physical", "Weight", AttributeKind.Measure, [], Social, Min: 30, Max: 300, Unit: "kg"),
        // D473: body type takes several descriptors now (#663: don't force one label); a saved single answer still reads.
        Multi("body-type", "physical", "Body type", Social, [.. L(("slim", "Slim"), ("average", "Average"), ("athletic", "Athletic"), ("muscular", "Muscular"),
            ("stocky", "Stocky"), ("curvy", "Curvy"), ("larger", "Large")), new("solid", "Solid", Deprecated: true), PreferNot], 3),
        Single("build", "physical", "Build", Social, WithPreferNot(("petite", "Petite"), ("medium", "Medium frame"), ("broad", "Broad"), ("heavyset", "Heavyset"))),
        // DEFAULT: complexion is never filterable, so it can't become a proxy for ethnicity in Explore.
        Single("complexion", "physical", "Complexion", Social, WithPreferNot(("fair", "Fair"), ("light", "Light"), ("medium", "Medium"), ("olive", "Olive"),
            ("tan", "Tan"), ("deep", "Deep"))) with { Unfilterable = true },
        Single("shoulders", "physical", "Shoulder width", Social, WithPreferNot(("narrow", "Narrow"), ("average", "Average"), ("broad", "Broad"))),
        Single("muscle-definition", "physical", "Muscle definition", Social, WithPreferNot(("soft", "Soft"), ("some", "Some definition"), ("toned", "Toned"),
            ("defined", "Well defined"), ("very", "Very muscular"))),
        // Face and hair.
        Single("eye-colour", "face-hair", "Eye colour", Social, L(("brown", "Brown"), ("blue", "Blue"), ("green", "Green"), ("hazel", "Hazel"), ("grey", "Grey"), ("amber", "Amber"), ("other", "Other"))),
        Single("hair-colour", "face-hair", "Hair colour", Social, L(("black", "Black"), ("brown", "Brown"), ("blonde", "Blonde"), ("red", "Red"), ("grey", "Grey or white"), ("dyed", "Coloured or dyed"), ("none", "No hair"))),
        Single("natural-hair-colour", "face-hair", "Natural hair colour", Social, NaturalHairColours),
        Single("hair-length", "face-hair", "Hair length", Social, L(("none", "Shaved or bald"), ("short", "Short"), ("medium", "Medium"), ("long", "Long"))),
        Single("hair-texture", "face-hair", "Hair texture", Social, WithPreferNot(("straight", "Straight"), ("wavy", "Wavy"), ("curly", "Curly"), ("coily", "Coily"))),
        Single("hairline", "face-hair", "Hairline", Social, WithPreferNot(("full", "Full"), ("receding", "Receding"), ("thinning", "Thinning"), ("bald", "Bald"))),
        Single("facial-hair", "face-hair", "Facial hair", Social, L(("none", "Clean-shaven"), ("stubble", "Stubble"), ("moustache", "Moustache"), ("goatee", "Goatee"), ("beard", "Beard"))),
        Single("freckles", "face-hair", "Freckles", Social, WithPreferNot(("none", "None"), ("some", "Some"), ("lots", "Lots"))),
        // Style and expression.
        Multi("style", "style-expression", "Personal style", Social, L(("casual", "Casual"), ("classic", "Classic"), ("sporty", "Sporty"), ("alternative", "Alternative"),
            ("smart", "Smart"), ("formal", "Formal"), ("eclectic", "Eclectic"), ("outdoorsy", "Outdoorsy"), ("creative", "Creative")), 3),
        Single("presentation", "style-expression", "Physical presentation", Social, WithPreferNot(("masculine", "Masculine"), ("feminine", "Feminine"),
            ("androgynous", "Androgynous"), ("mixed", "A mix"))),
        Single("glasses", "style-expression", "Glasses", Social, L(("never", "Never"), ("sometimes", "Sometimes"), ("regularly", "Regularly"))),
        Single("makeup", "style-expression", "Makeup", Social, WithPreferNot(("none", "Don't wear makeup"), ("occasions", "For occasions"), ("sometimes", "Sometimes"),
            ("everyday", "Every day"))),
        Single("nails", "style-expression", "Nail style", Social, WithPreferNot(("natural", "Natural"), ("manicured", "Short and manicured"), ("painted", "Painted"),
            ("long", "Long or acrylic"), ("varies", "It varies"))),
        Single("clothing-size", "style-expression", "Clothing size", Social, WithPreferNot(("xxs", "XXS"), ("xs", "XS"), ("s", "S"), ("m", "M"), ("l", "L"),
            ("xl", "XL"), ("xxl", "XXL"), ("3xl", "3XL"), ("4xl", "4XL or larger"))),
        // DEFAULT: EU sizes, the one system without separate men's and women's scales.
        Single("shoe-size", "style-expression", "Shoe size", Social, [.. Enumerable.Range(34, 17).Select(n => O("eu-" + n, "EU " + n)), PreferNot]),
        // Body art and grooming. Intimate piercings and grooming are in the separate intimate section (#663 §2).
        Single("tattoos", "body-art", "Tattoos", Social, L(("none", "None"), ("few", "A few"), ("many", "Many"), ("heavily", "Heavily tattooed"))),
        // D473: piercings by where they are (several fit); the D457 counts stay readable.
        Multi("piercings", "body-art", "Piercings", Social, [.. L(("none", "None"), ("ears", "Ears"), ("facial", "Face"), ("body", "Body")),
            new("few", "A few", Deprecated: true), new("many", "Many", Deprecated: true), PreferNot], 3),
        Single("body-hair", "body-art", "Body hair", Social, WithPreferNot(("smooth", "Smooth"), ("light", "Light"), ("moderate", "Moderate"), ("hairy", "Hairy"),
            ("very-hairy", "Very hairy"))),
        Multi("body-modifications", "body-art", "Body modifications", Social, WithPreferNot(("none", "None"), ("stretched-ears", "Stretched ears"),
            ("scarification", "Scarification"), ("implants", "Subdermal implants"), ("other", "Other")), 4),
        // DEFAULT: these can touch on health, so they're never filterable.
        Single("cosmetic-enhancements", "body-art", "Cosmetic enhancements", Social, NoneSome()) with { Unfilterable = true },
        Single("scars", "body-art", "Visible scars", Social, NoneSome()) with { Unfilterable = true },
        Single("birthmarks", "body-art", "Birthmarks", Social, NoneSome()),
        Single("stretch-marks", "body-art", "Stretch marks", Social, NoneSome()) with { Unfilterable = true },
        // D473 part 2 (#663 §2): Intimate characteristics, a separate locked section. Every detail optional, Dating only,
        // restricted (sealed, private by default, own consent, ID Verified both ways, viewer opt-in, connections only by
        // default). Measures are self-described, not verified, and stored in whole centimetres.
        Intimate(BodyMeasure("penis-length", "Penis length (erect)", 5, 30), "Measured erect, along the top from the base to the tip."),
        Intimate(BodyMeasure("penis-girth", "Penis girth (erect)", 5, 25), "Measured erect, around the thickest part (the circumference)."),
        Intimate(Single("circumcision", "intimate", "Circumcision", DatingOnly, [.. L(("circumcised", "Circumcised"), ("uncircumcised", "Uncircumcised"),
            ("other", "Other / self-described")), NotApplicable, PreferNot])),
        Intimate(Single("cup-size", "intimate", "Cup size", DatingOnly, [.. L(("aa", "AA"), ("a", "A"), ("b", "B"), ("c", "C"), ("d", "D"), ("dd", "DD"), ("e", "E"),
            ("f", "F"), ("ff", "FF"), ("g", "G"), ("gg", "GG"), ("h", "H"), ("hh", "HH"), ("j", "J"), ("jj", "JJ"), ("k", "K")), NotApplicable, PreferNot]),
            "Australian and UK cup sizes. A cup size depends on the band size, so on its own it isn't a measurement."),
        Intimate(BodyMeasure("band-size", "Band (underbust)", 55, 130), "Measured snugly around the ribcage, just under the bust."),
        Intimate(BodyMeasure("chest", "Chest", 60, 180), "Around the fullest part of the chest."),
        Intimate(BodyMeasure("waist", "Waist", 40, 180), "Around the natural waist, usually the narrowest part."),
        Intimate(BodyMeasure("hips", "Hips", 60, 180), "Around the fullest part of the hips."),
        Intimate(Single("buttocks", "intimate", "Buttocks shape", DatingOnly, WithPreferNot(("flat", "Flat"), ("average", "Average"), ("rounded", "Rounded"), ("prominent", "Prominent")))),
        Intimate(Single("pubic-hair", "intimate", "Pubic hair", DatingOnly, WithPreferNot(("natural", "Natural"), ("trimmed", "Trimmed"), ("partly-shaved", "Partially shaved"),
            ("shaved", "Completely shaved")))),
        Intimate(Single("intimate-piercings", "intimate", "Intimate piercings", DatingOnly, WithPreferNot(("none", "None"), ("one", "One"), ("multiple", "Multiple")))),
        Intimate(FreeText("intimate-piercing-details", "intimate", "Intimate piercings, in your own words", DatingOnly, 100),
            "Optional, a few words. Screened like your other text; no contact details."),
        // Lifestyle.
        Single("smoking", "lifestyle", "Smoking", Social, Frequency),
        Single("vaping", "lifestyle", "Vaping", Social, Frequency),
        Single("alcohol", "lifestyle", "Alcohol", Social, WithPreferNot(("never", "Never"), ("socially", "Socially"), ("often", "Often"))),
        Single("cannabis", "lifestyle", "Cannabis", Social, Frequency),
        Single("exercise", "lifestyle", "Exercise", Social, L(("never", "Never"), ("sometimes", "Sometimes"), ("often", "Often"), ("daily", "Every day"))),
        Single("diet", "lifestyle", "Diet", Social, L(("anything", "Eats anything"), ("vegetarian", "Vegetarian"), ("vegan", "Vegan"), ("pescatarian", "Pescatarian"), ("halal", "Halal"), ("kosher", "Kosher"), ("other", "Other"))),
        Single("sleep", "lifestyle", "Sleep schedule", Social, L(("early-bird", "Early bird"), ("night-owl", "Night owl"), ("flexible", "It varies"))),
        // Family and home.
        Single("children", "family", "Children", Social, WithPreferNot(("none", "Don't have children"), ("at-home", "Have children at home"), ("not-at-home", "Have children, not at home"))),
        Single("wants-children", "family", "Wants children", DatingOnly, WithPreferNot(("yes", "Wants children"), ("no", "Doesn't want children"), ("open", "Open to it"), ("unsure", "Not sure"))),
        Multi("pets", "family", "Pets", Social, L(("none", "No pets"), ("dog", "Dog"), ("cat", "Cat"), ("bird", "Bird"), ("fish", "Fish"), ("other", "Other pets")), 5),
        Single("wants-pets", "family", "Wants pets", Social, L(("yes", "Would like pets"), ("no", "Doesn't want pets"), ("open", "Open to it"))),
        Single("living", "family", "Living situation", Social, WithPreferNot(("alone", "Live alone"), ("housemates", "Live with housemates"), ("family", "Live with family"), ("partner", "Live with a partner"))),
        // Relationships and dating: Dating only.
        // D482 (#679, #680): the owner's options in the owner's order; existing ids kept (partnered, open, figuring-out).
        // "Not answered" is no row, never an option. Relationship style isn't filterable (DEFAULT: it can reveal sex life).
        Single("relationship-status", "relationships", "Relationship status", DatingOnly, WithPreferNot(("single", "Single"), ("dating", "Dating"),
            ("partnered", "In a relationship"), ("engaged", "Engaged"), ("married", "Married"), ("civil-partnership", "In a civil partnership"),
            ("de-facto", "In a de facto relationship"), ("separated", "Separated"), ("divorced", "Divorced"), ("widowed", "Widowed"),
            ("complicated", "It's complicated"), ("on-a-break", "On a relationship break"))),
        Single("relationship-structure", "relationships", "Relationship style", DatingOnly, WithPreferNot(("monogamous", "Monogamous"), ("open", "Open relationship"),
            ("cnm", "Consensually non-monogamous (CNM)"), ("polyamorous", "Polyamorous"), ("swinging", "Swinging"), ("relationship-anarchy", "Relationship anarchy"),
            ("exploring", "Exploring"), ("figuring-out", "Still figuring it out"))) with { Unfilterable = true },
        Multi("relationship-intentions", "relationships", "Looking for", DatingOnly, L(("long-term", "A long-term relationship"), ("short-term", "Something short-term"), ("dating", "Dating to see where it goes"), ("marriage", "Marriage"), ("unsure", "Not sure yet")), 3),
        Single("romantic-orientation", "relationships", "Romantic orientation", DatingOnly, [], sensitive: true),
        Single("dating-pace", "relationships", "Dating pace", DatingOnly, L(("slow", "Slow and steady"), ("steady", "Steady"), ("quick", "Happy to move quickly"))),
        Multi("affection", "relationships", "Affection style", DatingOnly, L(("words", "Kind words"), ("time", "Time together"), ("gifts", "Thoughtful gifts"), ("help", "Helping out"), ("touch", "Physical affection")), 3),
        Multi("date-activities", "relationships", "Favourite dates", DatingOnly, L(("coffee", "Coffee"), ("drinks", "Drinks"), ("dinner", "Dinner"), ("walk", "A walk"), ("outdoors", "Something outdoors"), ("show", "A show or gig"), ("museum", "A gallery or museum"), ("active", "Something active")), 5),
        Single("long-distance", "relationships", "Long distance", DatingOnly, L(("yes", "Open to long distance"), ("no", "Prefers someone nearby"), ("maybe", "Maybe, for the right person"))),
        // D463 (#448 free text): short answers, screened like About me and published per mode like every detail.
        FreeText("ideal-first-date", "relationships", "Ideal first date", DatingOnly, 200),
        FreeText("deal-breakers", "relationships", "Deal breakers", DatingOnly, 200),
        // Personality.
        Multi("traits", "personality", "Personality", Social, L(("adventurous", "Adventurous"), ("calm", "Calm"), ("curious", "Curious"), ("easygoing", "Easygoing"), ("funny", "Funny"), ("kind", "Kind"), ("organised", "Organised"), ("outgoing", "Outgoing"), ("thoughtful", "Thoughtful"), ("creative", "Creative"), ("ambitious", "Ambitious"), ("loyal", "Loyal")), 5),
        Single("social-energy", "personality", "Social energy", Social, L(("introvert", "Introvert"), ("ambivert", "Somewhere in between"), ("extrovert", "Extrovert"))),
        Multi("social-preferences", "personality", "Socialising", Social, L(("one-on-one", "One-on-one"), ("small-groups", "Small groups"), ("big-groups", "Big groups"), ("quiet-nights", "Quiet nights in"), ("going-out", "Going out")), 3),
        Multi("humour", "personality", "Humour", Social, L(("dry", "Dry"), ("silly", "Silly"), ("witty", "Witty"), ("dark", "Dark"), ("puns", "Puns")), 3),
        Multi("weekends", "personality", "Weekends", Social, L(("outdoors", "Outdoors"), ("social", "Catching up with friends"), ("relaxing", "Relaxing at home"), ("sport", "Sport"), ("exploring", "Exploring somewhere new"), ("working", "Working on projects")), 3),
        // Interests: shared interests (#452) compare these ids only.
        Multi("interests", "interests", "Interests", AllModes, Interests),
        FreeText("favourite-music", "interests", "Favourite music", Social, 150),
        FreeText("favourite-films", "interests", "Favourite films", Social, 150),
        FreeText("favourite-tv", "interests", "Favourite TV", Social, 150),
        // D473 (#663 §3): identity and background. Languages are ordinary details (as D457); native languages are never
        // filterable (DEFAULT: they can stand in for ethnic origin). Everything else here is restricted sensitive identity:
        // consent first, encrypted, private by default, never filtered, compared or shown in Explore. Nationality and
        // ethnicity are separate; nothing is ever inferred.
        Multi("ethnicity", "background", "Ethnicity", Social, Ethnicities, 6) with { Restriction = DetailRestriction.SensitiveIdentity },
        FreeText("ethnicity-own-words", "background", "Ethnicity, in your own words", Social, 60) with { Restriction = DetailRestriction.SensitiveIdentity },
        Multi("nationality", "background", "Nationality", Social, CountryOptions(("stateless", "Stateless")), 3) with { Restriction = DetailRestriction.SensitiveIdentity },
        Single("country-of-birth", "background", "Country of birth", Social, CountryOptions()) with { Restriction = DetailRestriction.SensitiveIdentity },
        FreeText("cultural-background", "background", "Cultural background", Social, 100) with { Restriction = DetailRestriction.SensitiveIdentity },
        FreeText("cultural-traditions", "background", "Cultural traditions", Social, 150) with { Restriction = DetailRestriction.SensitiveIdentity },
        Multi("languages", "background", "Languages", AllModes, Languages, 8),
        Multi("languages-native", "background", "Native languages", AllModes, Languages, 3) with { Unfilterable = true },
        Multi("languages-learning", "background", "Learning", AllModes, Languages, 4),
        // Religion and spiritual beliefs are separate details (#663 §3), each with its own self-description.
        Single("religion", "background", "Religion", Social, WithPreferNot(("no-religion", "No religion"), ("atheist", "Atheist"), ("agnostic", "Agnostic"),
            ("spiritual-not-religious", "Spiritual but not religious"), ("bahai", "Bahá'í"), ("buddhist", "Buddhist"), ("christian-catholic", "Christian – Catholic"),
            ("christian-orthodox", "Christian – Orthodox"), ("christian-protestant", "Christian – Protestant"), ("christian-other", "Christian – other"),
            ("hindu", "Hindu"), ("jewish", "Jewish"), ("muslim", "Muslim"), ("sikh", "Sikh"), ("first-nations", "First Nations spirituality"), ("pagan", "Pagan"),
            ("other", "Other / self-described"))) with { Restriction = DetailRestriction.SensitiveIdentity },
        FreeText("religion-own-words", "background", "Religion, in your own words", Social, 60) with { Restriction = DetailRestriction.SensitiveIdentity },
        Single("spirituality", "background", "Spiritual beliefs", Social, WithPreferNot(("not-spiritual", "Not spiritual"), ("spiritual-not-religious", "Spiritual but not religious"),
            ("spiritual-religious", "Spiritual and religious"), ("atheist", "Atheist"), ("agnostic", "Agnostic"), ("exploring", "Still exploring"),
            ("other", "Other / self-described"))) with { Restriction = DetailRestriction.SensitiveIdentity },
        FreeText("spirituality-own-words", "background", "Spiritual beliefs, in your own words", Social, 60) with { Restriction = DetailRestriction.SensitiveIdentity },
        // D473 (#663 §4): education and work, after appearance and identity. Employer and institution are optional, never required.
        Single("education", "work", "Education", AllModes, WithPreferNot(("school", "Secondary school"), ("trade", "Vocational or trade (TAFE)"), ("certificate", "Certificate or diploma"),
            ("bachelor", "Bachelor's degree"), ("postgraduate", "Postgraduate degree"), ("doctorate", "Doctorate"), ("studying", "Studying now"), ("other", "Other"))),
        FreeText("institution", "work", "School, college or university", AllModes, 60),
        Multi("employment", "work", "Employment", AllModes, WithPreferNot(("full-time", "Full-time"), ("part-time", "Part-time"), ("casual", "Casual"), ("contract", "Contract"),
            ("self-employed", "Self-employed"), ("business-owner", "Business owner"), ("student", "Student"), ("seeking-work", "Looking for work"),
            ("not-working", "Not currently working"), ("retired", "Retired"), ("caring", "Caring responsibilities"), ("other", "Other")), 3),
        Single("industry", "work", "Field of work", AllModes, WithPreferNot(("agriculture", "Agriculture"), ("arts-media", "Arts and media"), ("community", "Community services"),
            ("education", "Education"), ("engineering", "Engineering"), ("finance", "Finance"), ("government", "Government"), ("healthcare", "Healthcare"),
            ("hospitality", "Hospitality"), ("legal", "Legal"), ("professional", "Professional services"), ("retail", "Retail"), ("science", "Science"),
            ("technology", "Technology"), ("trades", "Trades"), ("transport", "Transport"), ("other", "Other"))),
        FreeText("occupation", "work", "Occupation", AllModes, 60),
        FreeText("employer", "work", "Employer", AllModes, 60),
        // D473: income is restricted (private by default, never filtered or ranked, no verification implied) without the
        // sensitive-identity consent; Dating only (DEFAULT).
        Single("income", "work", "Annual income (before tax)", DatingOnly, IncomeBands) with { Restriction = DetailRestriction.Income },
        // Beliefs and values: unavailable until reviewed (#448 §5; not part of #663).
        Single("politics", "beliefs", "Political views", Social, [], sensitive: true),
        Multi("causes", "beliefs", "Causes I care about", Social, [], sensitive: true),
        // Astrology.
        Single("star-sign", "astrology", "Star sign", Social, L(("aries", "Aries"), ("taurus", "Taurus"), ("gemini", "Gemini"), ("cancer", "Cancer"), ("leo", "Leo"), ("virgo", "Virgo"), ("libra", "Libra"), ("scorpio", "Scorpio"), ("sagittarius", "Sagittarius"), ("capricorn", "Capricorn"), ("aquarius", "Aquarius"), ("pisces", "Pisces"))),
        Single("chinese-zodiac", "astrology", "Chinese zodiac", Social, L(("rat", "Rat"), ("ox", "Ox"), ("tiger", "Tiger"), ("rabbit", "Rabbit"), ("dragon", "Dragon"), ("snake", "Snake"), ("horse", "Horse"), ("goat", "Goat"), ("monkey", "Monkey"), ("rooster", "Rooster"), ("dog", "Dog"), ("pig", "Pig"))),
        // Communication (#570): they inform people and never block a message (messaging rules stay in the safety settings).
        Single("reply-frequency", "communication", "Replies", AllModes, L(("frequent", "Replies often"), ("daily", "Replies daily"), ("when-available", "Replies when available"), ("flexible", "Flexible"))),
        Multi("communication-methods", "communication", "Prefers to talk by", AllModes, L(("messaging", "Messaging"), ("voice", "Voice calls"), ("video", "Video calls"), ("in-person", "Meeting in person")), 4),
        Flag("chat-first", "communication", "Likes to chat before meeting", AllModes),
        Flag("voice-calls", "communication", "Open to voice calls", AllModes),
        Flag("video-calls", "communication", "Open to video calls", AllModes),
        Flag("arranged-meetings", "communication", "Prefers arranged meet-ups to spontaneous ones", AllModes),
        // D463 (#570): boundaries inform people; they never block a message.
        FreeText("communication-boundaries", "communication", "Boundaries", AllModes, 200),
        // Availability (#571): general availability only; trips stay in the travel subsystem.
        Multi("availability", "availability", "Usually free", AllModes, L(("weekdays", "Weekdays"), ("weekday-evenings", "Weekday evenings"), ("weekends", "Weekends"), ("daytime", "Daytime"), ("evenings", "Evenings"), ("flexible", "Flexible"), ("arranged", "By arrangement")), 7),
        Multi("travel-interests", "availability", "Travel interests", Social, L(("beach", "Beaches"), ("cities", "Cities"), ("nature", "Nature"), ("food", "Food"), ("culture", "Culture"), ("road-trips", "Road trips")), 4),
        Single("travel-style", "availability", "Travel style", Social, L(("planner", "Plans everything"), ("spontaneous", "Spontaneous"), ("mix", "A bit of both"))),
        // Accessibility: health-related, so unavailable until reviewed.
        Multi("accessibility", "accessibility", "Accessibility", AllModes, [], sensitive: true),
    ];


    private static readonly Dictionary<string, AttributeDefinition> ById = All.ToDictionary(a => a.Id);

    public static AttributeDefinition? Find(string? id) => id is not null && ById.TryGetValue(id, out var d) ? d : null;

    /// <summary>
    /// Checks a value against its definition and returns it in canonical JSON (option ids in catalogue order, no repeats).
    /// Deprecated options can be kept but not newly chosen. D473: a restricted detail is unavailable unless the server's
    /// restricted-details flag is on (<paramref name="restrictedEnabled"/>); part 2: an intimate one, the intimate flag.
    /// </summary>
    public static AttributeRefusal Check(string? id, JsonElement value, IReadOnlyCollection<string>? modes, out string canonical, out List<string> cleanModes,
        IReadOnlyCollection<string>? currentOptions = null, bool restrictedEnabled = false, bool intimateEnabled = false)
    {
        (canonical, cleanModes) = ("", []);
        var definition = Find(id);
        if (definition is null) return AttributeRefusal.Unknown;
        if (!definition.AvailableWith(restrictedEnabled, intimateEnabled)) return AttributeRefusal.Unavailable;
        var asked = modes ?? [];
        if (asked.Count > AllModes.Count || asked.Any(m => !definition.Modes.Contains(m)) || asked.Distinct().Count() != asked.Count) return AttributeRefusal.InvalidModes;
        cleanModes = AllModes.Where(asked.Contains).ToList();
        bool Allowed(string option) => definition.Options.FirstOrDefault(o => o.Id == option) is { } o && (!o.Deprecated || currentOptions?.Contains(option) == true);
        switch (definition.Kind)
        {
            case AttributeKind.Single when value.ValueKind == JsonValueKind.String && value.GetString() is { } one && Allowed(one):
                canonical = JsonSerializer.Serialize(one); return AttributeRefusal.None;
            case AttributeKind.Multi when value.ValueKind == JsonValueKind.Array:
                var chosen = value.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : null).ToList();
                if (chosen.Count == 0 || chosen.Count > definition.MaxChoices || chosen.Any(c => c is null || !Allowed(c)) || chosen.Distinct().Count() != chosen.Count)
                    return AttributeRefusal.InvalidValue;
                canonical = JsonSerializer.Serialize(definition.Options.Select(o => o.Id).Where(chosen.Contains).ToList()); return AttributeRefusal.None;
            case AttributeKind.Boolean when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                canonical = value.GetBoolean() ? "true" : "false"; return AttributeRefusal.None;
            case AttributeKind.Measure when value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n >= definition.Min && n <= definition.Max:
                canonical = n.ToString(System.Globalization.CultureInfo.InvariantCulture); return AttributeRefusal.None;
            case AttributeKind.Text when value.ValueKind == JsonValueKind.String:
                // D463: one trimmed line or a few, no control characters, within the detail's length, no contact details.
                var text = CleanText(value.GetString());
                if (text is null || text.Length > definition.Max || text.Any(c => char.IsControl(c) && c != '\n')) return AttributeRefusal.InvalidValue;
                if (PictureTextPolicy.ContactDetails(text)) return AttributeRefusal.ContactDetails;
                canonical = JsonSerializer.Serialize(text); return AttributeRefusal.None;
            default: return AttributeRefusal.InvalidValue;
        }
    }

    /// <summary>D463: free text trimmed, line endings as \n, at most two blank-free line breaks in a row; null when empty.</summary>
    public static string? CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var lines = value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.Trim());
        var text = string.Join('\n', lines);
        while (text.Contains("\n\n\n", StringComparison.Ordinal)) text = text.Replace("\n\n\n", "\n\n", StringComparison.Ordinal);
        return text.Trim();
    }

    /// <summary>D463: a free-text value's text, or null when the value isn't a string.</summary>
    public static string? TextOf(string json)
    {
        try { using var doc = JsonDocument.Parse(json); return doc.RootElement.ValueKind == JsonValueKind.String ? doc.RootElement.GetString() : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// D463: the text-review source id of one member's free-text detail: stable for the account and detail, so a review
    /// finding names exactly one detail and a later removal can be matched to it.
    /// </summary>
    public static Guid TextSourceId(Guid account, string detail)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"swoovr:profile-detail:{account:D}:{detail}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <summary>The option ids a stored value holds (empty for a yes/no, a measure or free text).</summary>
    public static IReadOnlyList<string> OptionIds(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind switch
            {
                JsonValueKind.String => [doc.RootElement.GetString()!],
                JsonValueKind.Array => doc.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList(),
                _ => [],
            };
        }
        catch (JsonException) { return []; }
    }

    /// <summary>
    /// The labels a viewer reads for one published value, or null when it isn't shown: unknown, unavailable (a sensitive or
    /// retired detail), not published in this mode, or not valid for it. "Prefer not to say" is shown as the member chose it.
    /// D473: a restricted detail is never shown through here (its stored value is sealed); only <see cref="ShownRestricted"/>
    /// reads one, and only the profile view calls that. So profile versions, shared interests and anything else built on
    /// this never carry a restricted value.
    /// </summary>
    public static IReadOnlyList<string>? Shown(ProfileAttributeValue value, string mode, string? units = null)
    {
        var definition = Find(value.AttributeId);
        if (definition is null || definition.Restricted || value.SealedValue is not null) return null;
        return Labels(definition, value.Value, value.Modes, mode, units);
    }

    /// <summary>
    /// D473: the labels of a restricted detail's opened value (<paramref name="opened"/>, canonical JSON) where it's
    /// published in this mode, or null. Null whenever the flag is off, so existing values are hidden from everyone.
    /// </summary>
    public static IReadOnlyList<string>? ShownRestricted(ProfileAttributeValue value, string? opened, string mode, bool restrictedEnabled, string? units = null)
    {
        var definition = Find(value.AttributeId);
        // Part 2: never an intimate detail; only ShownIntimate reads those, after the viewer's eligibility is decided.
        if (definition is not { Restricted: true, Intimate: false } || opened is null || !restrictedEnabled) return null;
        return Labels(definition, opened, value.Modes, mode, units, restrictedEnabled);
    }

    /// <summary>
    /// D473 part 2 (#663 §2): the labels of an intimate detail's opened value, or null. Only for an
    /// <paramref name="audience"/> the profile view decided is eligible (IntimateDetailPolicy: the flag, Dating, both ID
    /// Verified, the viewer's opt-in, no block or restriction); only in Dating, only where published there, and a
    /// connections-only detail only for a viewer connected with its owner in Dating.
    /// </summary>
    public static IReadOnlyList<string>? ShownIntimate(ProfileAttributeValue value, string? opened, string mode, IntimateAudience? audience, string? units = null)
    {
        var definition = Find(value.AttributeId);
        if (definition is not { Intimate: true } || opened is null || audience is null || mode != IntimateDetailPolicy.Mode) return null;
        if (value.ConnectionsOnly && !audience.Connected) return null;
        return Labels(definition, opened, value.Modes, mode, units, intimateEnabled: true);
    }

    /// <summary>The labels of every option in a value, for the member's own export and staff opening with a reason (D473).</summary>
    public static IReadOnlyList<string> AllLabels(AttributeDefinition definition, string json, string? units = null) =>
        Labels(definition, json, AllModes, AllModes.First(definition.Modes.Contains), units, true, ignoreModes: true, intimateEnabled: true) ?? [];

    private static IReadOnlyList<string>? Labels(AttributeDefinition definition, string json, IReadOnlyList<string> published, string mode, string? units,
        bool restrictedEnabled = false, bool ignoreModes = false, bool intimateEnabled = false)
    {
        if (!definition.AvailableWith(restrictedEnabled, intimateEnabled) || !definition.Modes.Contains(mode) || !ignoreModes && !published.Contains(mode)) return null;
        switch (definition.Kind)
        {
            case AttributeKind.Boolean: return json == "true" ? ["Yes"] : json == "false" ? ["No"] : null;
            case AttributeKind.Measure:
                // D468: in the viewer's units; with none given (moderation snapshots), both.
                return int.TryParse(json, out var n) ? [definition.Unit switch { "cm" => Height(n, units), "kg" => Weight(n, units), BodyUnit => Length(n, units), _ => $"{n} {definition.Unit}" }] : null;
            case AttributeKind.Text: return TextOf(json) is { Length: > 0 } text ? [text] : null;
            default:
                var labels = OptionIds(json).Select(id => definition.Options.FirstOrDefault(o => o.Id == id)?.Label).Where(l => l is not null).Select(l => l!).ToList();
                return labels.Count == 0 ? null : labels;
        }
    }

    /// <summary>
    /// D473: a stored value as its detail reads it now: a single answer saved before a detail took several (body type,
    /// piercings) reads as a list of one. Anything else is returned as stored.
    /// </summary>
    public static string Normalised(AttributeDefinition definition, string json)
    {
        if (definition.Kind != AttributeKind.Multi) return json;
        try { using var doc = JsonDocument.Parse(json); return doc.RootElement.ValueKind == JsonValueKind.String ? JsonSerializer.Serialize(new[] { doc.RootElement.GetString() }) : json; }
        catch (JsonException) { return json; }
    }

    /// <summary>
    /// Issue 452 (D459): "You both like…": the interests both members chose and both published in this mode, as labels in
    /// catalogue order. Publishing your own interests in a mode is opting in; nothing hidden, inferred or sensitive is
    /// compared, and there is no score. Empty when either side hasn't published them there.
    /// </summary>
    public static IReadOnlyList<string> SharedInterests(ProfileAttributeValue? mine, ProfileAttributeValue? theirs, string mode)
    {
        if (mine is null || theirs is null || mine.AttributeId != "interests" || theirs.AttributeId != "interests") return [];
        if (Shown(mine, mode) is null || Shown(theirs, mode) is null) return [];
        var both = OptionIds(mine.Value).Intersect(OptionIds(theirs.Value)).ToHashSet();
        return Find("interests")!.Options.Where(o => both.Contains(o.Id)).Select(o => o.Label).ToList();
    }

    /// <summary>"178 cm (5′10″)": both units from the canonical centimetres.</summary>
    public static string Height(int centimetres, string? units = null)
    {
        var inches = (int)Math.Round(centimetres / 2.54);
        return units switch
        {
            MeasurementUnits.Metric => $"{centimetres} cm",
            MeasurementUnits.Imperial => $"{inches / 12}′{inches % 12}″",
            _ => $"{centimetres} cm ({inches / 12}′{inches % 12}″)",
        };
    }

    /// <summary>D473 (D468 units): "70 kg (154 lb)": weight from the canonical whole kilograms.</summary>
    public static string Weight(int kilograms, string? units = null)
    {
        var pounds = Pounds(kilograms);
        return units switch { MeasurementUnits.Metric => $"{kilograms} kg", MeasurementUnits.Imperial => $"{pounds} lb", _ => $"{kilograms} kg ({pounds} lb)" };
    }

    /// <summary>D473 part 2 (D468 units): "15 cm (5.9 in)": a body measurement from the canonical whole centimetres.</summary>
    public static string Length(int centimetres, string? units = null)
    {
        var inches = Inches(centimetres).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        return units switch { MeasurementUnits.Metric => $"{centimetres} cm", MeasurementUnits.Imperial => $"{inches} in", _ => $"{centimetres} cm ({inches} in)" };
    }

    /// <summary>D473 part 2: inches to one decimal for whole centimetres, and back (an imperial entry is stored as the nearest centimetre).</summary>
    public static double Inches(int centimetres) => Math.Round(centimetres / 2.54, 1);
    public static int CentimetresFromInches(double inches) => (int)Math.Round(inches * 2.54);

    /// <summary>D473: whole pounds for whole kilograms, and back (an imperial entry is stored as the nearest kilogram).</summary>
    public static int Pounds(int kilograms) => (int)Math.Round(kilograms * 2.20462262);
    public static int Kilograms(int pounds) => (int)Math.Round(pounds / 2.20462262);

    /// <summary>D468: feet and inches entered by an imperial member, as the stored whole centimetres.</summary>
    public static int Centimetres(int feet, int inches) => (int)Math.Round((feet * 12 + inches) * 2.54);
}
