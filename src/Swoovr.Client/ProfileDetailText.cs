namespace Swoovr.Client;

/// <summary>Issue 448 (D457): wording for profile details on the web.</summary>
public static class ProfileDetailText
{
    /// <summary>Issue 571 (D460): "Visiting Adelaide until 10 Dec" or "Upcoming visit to Adelaide, 3–10 Dec" (city and dates only).</summary>
    public static string Trip(Swoovr.Contracts.ProfileTravelView trip)
    {
        string Day(DateOnly d) => d.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture);
        return trip.Visiting ? $"Visiting {trip.City} until {Day(trip.Departure)}" : $"Upcoming visit to {trip.City}, {Day(trip.Arrival)}–{Day(trip.Departure)}";
    }

    /// <summary>Issue 452 (D459): "You both like hiking", "You both like hiking and travel", "You both like a, b and c".</summary>
    public static string BothLike(IReadOnlyList<string> labels)
    {
        var lower = labels.Select(l => l.Length > 1 && char.IsUpper(l[0]) && !char.IsUpper(l[1]) && l != "TV" && l != "DIY" ? char.ToLowerInvariant(l[0]) + l[1..] : l).ToList();
        return "You both like " + (lower.Count == 1 ? lower[0] : string.Join(", ", lower.Take(lower.Count - 1)) + " and " + lower[^1]);
    }

    /// <summary>Issue 638 (D462): one card on the person page, with its heading and its Lucide outline icon (decorative).</summary>
    public sealed record Section(string Id, string Label, string Icon);

    /// <summary>
    /// Issue 638 (D462): the person page's cards, in order. Each D457 category maps to one card; Astrology and anything
    /// not listed (a category added later) goes to More details. Height is a key fact beside the name, not here.
    /// </summary>
    public static readonly IReadOnlyList<Section> Sections =
    [
        // D464 (#450): prompts first, question above answer.
        // D473 part 2 (Issue 663 §2): Intimate characteristics, its own card with a lock, only ever sent to an eligible Dating viewer.
        new("prompts", "Prompts", "chat"), new("appearance", "Appearance", "shirt"), new("intimate", "Intimate characteristics", "lock"), new("relationships", "Relationships & dating", "heart"), new("family", "Family & home", "home"),
        new("lifestyle", "Lifestyle", "leaf"), new("personality", "Personality & social", "smile"), new("interests", "Interests", "zap"),
        new("background", "Identity & background", "globe"), new("work", "Education & work", "briefcase"), new("communication", "Communication", "chat"),
        new("availability", "Availability & travel", "calendar"), new("more", "More details", "sparkles"),
    ];

    /// <summary>D500 (#573): the modes card's key and its name in the member's layout settings (on a profile it reads "Here for").</summary>
    public const string ModesSection = "modes";

    /// <summary>D500 (#573): every card a member can move, with its name, in the default order (the same keys as the API's ProfileLayout).</summary>
    public static IReadOnlyList<Section> LayoutSections { get; } = [.. Sections, new(ModesSection, "Here for (your modes)", "users")];

    /// <summary>D500 (#573): the full order to show: the member's keys still known, each once, then the rest in default order.</summary>
    public static IReadOnlyList<string> LayoutOrder(IReadOnlyList<string>? order)
    {
        var known = (order ?? []).Where(k => LayoutSections.Any(s => s.Id == k)).Distinct().ToList();
        return [.. known, .. LayoutSections.Select(s => s.Id).Where(k => !known.Contains(k))];
    }

    /// <summary>
    /// D473 (#663 §1): the four general appearance groups share the one Appearance card (D462), each under its own small
    /// heading, in this order.
    /// </summary>
    public static readonly IReadOnlyList<string> AppearanceGroups = ["physical", "face-hair", "style-expression", "body-art"];

    /// <summary>Issue 638: the card a detail's category belongs in.</summary>
    public static string SectionFor(string category) => AppearanceGroups.Contains(category) ? "appearance"
        : category != "more" && Sections.Any(s => s.Id == category) ? category : "more";

    /// <summary>
    /// D473 part 2 (notice 0.23): shown where a member turns on Show me intimate details and on every intimate card
    /// (the same words as IntimateDetailPolicy.NotConsent on the server).
    /// </summary>
    public const string IntimateNotConsent = "Viewing these details is not consent to sexual contact, explicit messages or images.";

    /// <summary>D473 part 2: the stored whole centimetres of an intimate measurement as inches (one decimal), and an imperial entry back.</summary>
    public static double Inches(int centimetres) => Math.Round(centimetres / 2.54, 1);
    public static int CentimetresFromInches(double inches) => (int)Math.Round(inches * 2.54);

    /// <summary>Issue 638: height shows as a key fact beside the name, not in Appearance.</summary>
    public const string HeightId = "height";

    /// <summary>Issue 638: the Dating "Looking for" detail joins the viewed mode's "Looking for" chips near the top.</summary>
    public const string IntentionsId = "relationship-intentions";

    /// <summary>Issue 638: the mode's "Looking for" chips, then the person's Dating "Looking for" detail, each label once.</summary>
    public static IReadOnlyList<string> LookingFor(IReadOnlyList<string> intentions, IEnumerable<string>? detail) =>
        intentions.Concat(detail ?? []).DistinctBy(l => l.Trim().ToLowerInvariant()).ToList();

    /// <summary>"5′10″" from centimetres, shown beside the metric height field (the profile shows the viewer's units, D468).</summary>
    public static string Height(int centimetres)
    {
        var inches = (int)Math.Round(centimetres / 2.54);
        return $"About {inches / 12}′{inches % 12}″";
    }

    /// <summary>D468 (#644): stored centimetres as feet and inches, for the imperial height fields.</summary>
    public static (int Feet, int Inches) FeetInches(int centimetres)
    {
        var inches = (int)Math.Round(centimetres / 2.54);
        return (inches / 12, inches % 12);
    }

    /// <summary>D473 (D468 units): the stored whole kilograms as whole pounds, and an imperial entry as the stored kilograms.</summary>
    public static int Pounds(int kilograms) => (int)Math.Round(kilograms * 2.20462262);
    public static int Kilograms(int pounds) => (int)Math.Round(pounds / 2.20462262);

    /// <summary>D468: feet and inches as the whole centimetres the API stores (the same rounding as the server).</summary>
    public static int Centimetres(int feet, int inches) => (int)Math.Round((feet * 12 + inches) * 2.54);
}
