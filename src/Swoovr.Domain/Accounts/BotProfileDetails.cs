namespace Swoovr.Domain;

/// <summary>
/// Issue 763 (D505, DEFAULT): an official bot's public profile details, written by an Admin. Plain text only (never HTML or
/// markdown; clients render it as text). Display name, modes, markets, status and the welcome stay where they were
/// (MemberProfile, bot_mode_authorisations, bot_markets, MemberProfile.BotWelcome). Revision is the optimistic concurrency
/// counter: a save names the revision it read and loses to any save made since (409 revision-conflict).
/// </summary>
public sealed class BotProfileDetails
{
    public Guid AccountId { get; set; }
    public string? Headline { get; set; }
    public string? ShortBio { get; set; }
    public string? Description { get; set; }
    /// <summary>Short language codes from <see cref="BotProfileDetailsPolicy.Languages"/>, in that order.</summary>
    public List<string> Languages { get; set; } = [];
    /// <summary>Machine ids from <see cref="BotProfileDetailsPolicy.Capabilities"/>, in that order.</summary>
    public List<string> Capabilities { get; set; } = [];
    public long Revision { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

public enum BotProfileDetailsError { None, HeadlineTooLong, ShortBioTooLong, DescriptionTooLong, ControlCharacters, UnknownLanguage, UnknownCapability, TooMany }

/// <summary>Issue 763 (D505): the limits and closed lists for <see cref="BotProfileDetails"/>.</summary>
public static class BotProfileDetailsPolicy
{
    public const int HeadlineMax = 80;
    public const int ShortBioMax = 160;
    public const int DescriptionMax = 1000;

    /// <summary>D505 DEFAULT: the languages a bot may say it answers in (ISO 639-1). Labels live in the clients.</summary>
    public static readonly IReadOnlyList<string> Languages = ["en", "es", "fr", "de", "it", "pt", "zh", "ja"];

    /// <summary>D505 DEFAULT: what a bot can help with, as machine ids. Labels live in the clients.</summary>
    public static readonly IReadOnlyList<string> Capabilities = ["conversation-topics", "profile-tips", "safety-info", "human-review"];

    /// <summary>Trimmed text, or null when blank.</summary>
    public static string? Clean(string? text) => text?.Trim() is { Length: > 0 } trimmed ? trimmed : null;

    /// <summary>
    /// The details as submitted: headline and short bio are one line each (no control characters at all); the description
    /// may have new lines and tabs (the message rules, MessagingPolicy.CleanText). Languages and capabilities come only from
    /// the closed lists; duplicates collapse.
    /// </summary>
    public static BotProfileDetailsError Check(string? headline, string? shortBio, string? description, IEnumerable<string>? languages, IEnumerable<string>? capabilities)
    {
        if (Clean(headline) is { } h && h.Length > HeadlineMax) return BotProfileDetailsError.HeadlineTooLong;
        if (Clean(shortBio) is { } s && s.Length > ShortBioMax) return BotProfileDetailsError.ShortBioTooLong;
        if (Clean(description) is { } d && d.Length > DescriptionMax) return BotProfileDetailsError.DescriptionTooLong;
        if (new[] { Clean(headline), Clean(shortBio) }.OfType<string>().Any(t => t.Any(char.IsControl))
            || Clean(description) is { } body && MessagingPolicy.CleanText(body) is null) return BotProfileDetailsError.ControlCharacters;
        var langs = (languages ?? []).ToList();
        var caps = (capabilities ?? []).ToList();
        if (langs.Count > 32 || caps.Count > 32) return BotProfileDetailsError.TooMany;
        if (langs.Any(l => !Languages.Contains(l))) return BotProfileDetailsError.UnknownLanguage;
        if (caps.Any(c => !Capabilities.Contains(c))) return BotProfileDetailsError.UnknownCapability;
        return BotProfileDetailsError.None;
    }

    /// <summary>The known values chosen, once each, in the closed list's order.</summary>
    public static List<string> Ordered(IEnumerable<string>? chosen, IReadOnlyList<string> known)
    {
        var set = (chosen ?? []).ToHashSet(StringComparer.Ordinal);
        return known.Where(set.Contains).ToList();
    }
}
