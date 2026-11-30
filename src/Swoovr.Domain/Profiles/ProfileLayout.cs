namespace Swoovr.Domain;

/// <summary>
/// D500 (#573): the order of the cards on a member's profile, chosen by the member. Only the cards under the hero move: the
/// hero itself (photos, name, badges, actions, About me, key facts, Looking for) and every safety action stay where they
/// are. Ordering never changes who may see what: a card the viewer may not see is still left out wherever it sits.
/// </summary>
public static class ProfileLayout
{
    /// <summary>
    /// Every reorderable card, in today's default order (the person page's detail cards, ProfileDetailText.Sections, then
    /// the modes card). A card added later is appended here, so a stored order still shows it (at the end).
    /// </summary>
    public static readonly IReadOnlyList<string> Sections =
    [
        "prompts", "appearance", "intimate", "relationships", "family", "lifestyle", "personality", "interests",
        "background", "work", "communication", "availability", "more", "modes",
    ];

    /// <summary>The longest scheme id a profile accent may store (themes.json ids are short words).</summary>
    public const int AccentMax = 16;

    /// <summary>
    /// Checks a requested order. Null or an order equal to the default stores null (the default, which follows any change to
    /// the default later). Only known keys, each once; keys left out are appended in default order. False refuses it.
    /// </summary>
    public static bool TryOrder(IReadOnlyList<string>? requested, out List<string>? stored)
    {
        stored = null;
        if (requested is null) return true;
        if (requested.Any(k => k is null || !Sections.Contains(k, StringComparer.Ordinal))) return false;
        if (requested.Distinct(StringComparer.Ordinal).Count() != requested.Count) return false;
        var full = Apply(requested);
        stored = full.SequenceEqual(Sections) ? null : full;
        return true;
    }

    /// <summary>
    /// The full order to show: the stored keys that are still known, each once, then every key not stored in default order.
    /// Null is the default order.
    /// </summary>
    public static List<string> Apply(IReadOnlyList<string>? stored)
    {
        var known = (stored ?? []).Where(k => k is not null && Sections.Contains(k, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        return [.. known, .. Sections.Where(k => !known.Contains(k, StringComparer.Ordinal))];
    }
}
