namespace Swoovr.Client;

/// <summary>
/// Issue 763 (D505, DEFAULT): the words for an official bot's profile, the same in Admin and on the web. The API owns the
/// closed lists (BotProfileDetailsPolicy) and checks every save; these are only their labels, in the same order. D504
/// (CONFIRMED): the badge and the visible profile text read "Official Swoovr Bot".
/// </summary>
public static class BotProfileText
{
    /// <summary>D504: the visible text beside the grey bird on a bot's profile, and the badge's accessible name.</summary>
    public static string Official => BadgeArtwork.Label("bot");

    public const int HeadlineMax = 80;
    public const int ShortBioMax = 160;
    public const int DescriptionMax = 1000;

    public static readonly (string Id, string Label)[] Languages =
        [("en", "English"), ("es", "Spanish"), ("fr", "French"), ("de", "German"), ("it", "Italian"), ("pt", "Portuguese"), ("zh", "Chinese"), ("ja", "Japanese")];

    public static readonly (string Id, string Label)[] Capabilities =
        [("conversation-topics", "Conversation topics"), ("profile-tips", "Profile tips"), ("safety-info", "Safety information"), ("human-review", "Passes questions to the Swoovr team")];

    /// <summary>The label for a code, or null for one this client doesn't know (it is then left out, never shown raw).</summary>
    public static string? Language(string id) => Languages.FirstOrDefault(l => l.Id == id).Label;
    public static string? Capability(string id) => Capabilities.FirstOrDefault(c => c.Id == id).Label;

    /// <summary>The known labels for a list of codes, in the list's own order.</summary>
    public static IReadOnlyList<string> LanguageLabels(IEnumerable<string>? ids) => (ids ?? []).Select(Language).OfType<string>().ToList();
    public static IReadOnlyList<string> CapabilityLabels(IEnumerable<string>? ids) => (ids ?? []).Select(Capability).OfType<string>().ToList();
}
