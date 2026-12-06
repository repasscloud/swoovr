using System.Globalization;

namespace Swoovr.Domain;

/// <summary>
/// D555 (#893, Q224.3 A): the Swoovr pages a staff reply in a bot request may link to. Staff send typed text plus up to
/// <see cref="MaxPerReply"/> links from this fixed list, never files, photos, locations or a typed URL (a URL in the text stays
/// plain text). Keys only, stored on the message; each client maps a key to its own route (the web in <c>StaffLinkText</c>),
/// so a link always opens inside Swoovr. <c>support-case:{id}</c> names one of the member's own support cases and is checked
/// against the member's own requests when it is sent.
/// </summary>
public static class StaffQuickLinks
{
    public const int MaxPerReply = 3;
    public const string NewCase = "support-new", Cases = "support", CasePrefix = "support-case:", Safety = "safety", SafetyAdvice = "safety-advice",
        Report = "report", MeetingSafety = "meeting-safety", Guidelines = "community-guidelines", Terms = "terms", Privacy = "privacy";

    /// <summary>The fixed pages, in the order Admin offers them (a support case is added per member).</summary>
    public static readonly IReadOnlyList<string> Fixed = [NewCase, Cases, Safety, SafetyAdvice, Report, MeetingSafety, Guidelines, Terms, Privacy];

    public static string Case(long id) => CasePrefix + id.ToString(CultureInfo.InvariantCulture);

    /// <summary>The support case id in a <c>support-case:{id}</c> key, or null.</summary>
    public static long? CaseId(string? key) =>
        key is not null && key.StartsWith(CasePrefix, StringComparison.Ordinal)
        && long.TryParse(key.AsSpan(CasePrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
        && key.Length == CasePrefix.Length + id.ToString(CultureInfo.InvariantCulture).Length ? id : null;

    public static bool Known(string? key) => key is not null && (Fixed.Contains(key) || CaseId(key) is not null);

    /// <summary>
    /// The links as stored: known keys only, without repeats, at most <see cref="MaxPerReply"/>. Null when none were chosen;
    /// Invalid when any key is unknown or there are too many (the reply is refused, never trimmed silently).
    /// </summary>
    public static (IReadOnlyList<string> Keys, bool Invalid) Clean(IReadOnlyList<string>? keys)
    {
        if (keys is null || keys.Count == 0) return ([], false);
        var distinct = keys.Select(k => k?.Trim() ?? "").Distinct(StringComparer.Ordinal).ToList();
        if (distinct.Count > MaxPerReply || distinct.Any(k => !Known(k))) return ([], true);
        return (distinct, false);
    }

    /// <summary>Stored form: keys separated by spaces (keys never contain one). Null for none.</summary>
    public static string? Store(IReadOnlyList<string> keys) => keys.Count == 0 ? null : string.Join(' ', keys);

    /// <summary>The stored keys again; unknown ones are dropped, so an old or edited row can never produce a link.</summary>
    public static IReadOnlyList<string> Read(string? stored) =>
        string.IsNullOrWhiteSpace(stored) ? [] : stored.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(Known).Take(MaxPerReply).ToList();

    /// <summary>Longest stored value: three case keys with the largest ids, plus separators.</summary>
    public const int StoredMax = 120;
}
