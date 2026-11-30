using Swoovr.Client;
using Swoovr.Contracts;
using Swoovr.Domain;

// D500 (#573): the profile's card order (known keys only, each once, missing ones appended, null the default) and the
// optional header accent (a themes.json scheme id only, set as a decoration from the generated themes.css).
static class ProfileLayoutChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(bool value, string label) { if (!value) throw new Exception("Profile layout: " + label); count++; }
        var defaults = ProfileLayout.Sections;
        Check(ProfileLayout.TryOrder(null, out var stored) && stored is null, "null keeps the default order");
        Check(ProfileLayout.TryOrder(defaults.ToList(), out stored) && stored is null, "the default order itself stores null");
        Check(ProfileLayout.TryOrder([], out stored) && stored is null, "an empty order is the default");
        Check(ProfileLayout.TryOrder(["modes", "interests"], out stored) && stored is not null
            && stored.Take(2).SequenceEqual(["modes", "interests"]) && stored.Skip(2).SequenceEqual(defaults.Where(k => k is not ("modes" or "interests")))
            && stored.Count == defaults.Count, "missing keys are appended in default order");
        Check(!ProfileLayout.TryOrder(["prompts", "video"], out _), "an unknown key is refused");
        Check(!ProfileLayout.TryOrder(["Prompts"], out _), "keys are exact (no case folding)");
        Check(!ProfileLayout.TryOrder(["prompts", "photos"], out _) && !ProfileLayout.TryOrder(["header"], out _) && !ProfileLayout.TryOrder(["safety"], out _),
            "the hero, photos and safety actions can't be ordered");
        Check(!ProfileLayout.TryOrder(["interests", "prompts", "interests"], out _), "a duplicate is refused");
        Check(!ProfileLayout.TryOrder([null!], out _), "a null key is refused");
        Check(ProfileLayout.Apply(null).SequenceEqual(defaults), "null shows the default order");
        Check(ProfileLayout.Apply(["retired", "work", "work", "prompts"]).SequenceEqual(new[] { "work", "prompts" }.Concat(defaults.Where(k => k is not ("work" or "prompts")))),
            "a stored order drops retired keys and repeats, and shows cards added later");
        // The web page's cards and the API's keys are the same list in the same default order.
        Check(ProfileDetailText.LayoutSections.Select(s => s.Id).SequenceEqual(defaults), "Client layout sections equal the API's ProfileLayout.Sections");
        Check(ProfileDetailText.LayoutOrder(null).SequenceEqual(defaults) && ProfileDetailText.LayoutOrder(["modes", "nope"]).First() == "modes"
            && ProfileDetailText.LayoutOrder(["modes", "nope"]).Count == defaults.Count, "Client applies an order like the API");
        // Accents: only the themes.json schemes (generated), never anything else.
        foreach (var scheme in AppearancePreferences.Schemes) Check(AppearanceValues.ValidScheme(scheme.Id), $"{scheme.Id} is a valid accent");
        Check(AppearancePreferences.Schemes.Count == 8, "eight personal schemes");
        Check(!AppearanceValues.ValidScheme(null) && !AppearanceValues.ValidScheme("") && !AppearanceValues.ValidScheme("Pride") && !AppearanceValues.ValidScheme("#FF0000")
            && !AppearanceValues.ValidScheme("brand"), "anything else is not a scheme");
        Check(AppearanceValues.Valid("pride", "dark") && !AppearanceValues.Valid("pride", "bright"), "appearance validation unchanged");
        var root = Directory.GetCurrentDirectory();
        while (!File.Exists(Path.Combine(root, "Swoovr.sln"))) root = Path.GetDirectoryName(root) ?? throw new Exception("Profile layout: repository root not found");
        var themes = File.ReadAllText(Path.Combine(root, "src/Swoovr.Web/wwwroot/themes.css"));
        foreach (var scheme in AppearancePreferences.Schemes)
        {
            Check(themes.Contains($":root[data-theme=\"light\"] [data-profile-accent=\"{scheme.Id}\"] {{ --profile-accent: {scheme.Light.Accent}; }}"), $"{scheme.Id} light accent from themes.json");
            Check(themes.Contains($":root[data-theme=\"dark\"] [data-profile-accent=\"{scheme.Id}\"] {{ --profile-accent: {scheme.Dark.Accent}; }}"), $"{scheme.Id} dark accent from themes.json");
        }
        Console.WriteLine($"PASS: profile layout (D500, issue 573), {count} checks.");
    }
}
