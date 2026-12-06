using System.Globalization;

namespace Swoovr.Client;

/// <summary>
/// D555 (#893, Q224.3 A): routes and labels for a staff reply's quick links (keys from Swoovr.Domain.StaffQuickLinks). Every
/// route is a Swoovr page; a key this client doesn't know has no route and isn't shown, so a reply can never send a member
/// somewhere unexpected.
/// </summary>
public static class StaffLinkText
{
    private const string CasePrefix = "support-case:";

    public static string? Path(string? key) => key switch
    {
        "support-new" => "/me/support/new",
        "support" => "/me/support",
        "safety" => "/me/safety",
        "safety-advice" => "/safety/advice",
        "report" => "/me/safety/report",
        "meeting-safety" => "/me/meeting-safety",
        "community-guidelines" => "/community-guidelines",
        "terms" => "/terms",
        "privacy" => "/privacy",
        _ => CaseId(key) is { } id ? "/me/support/" + id.ToString(CultureInfo.InvariantCulture) : null,
    };

    /// <summary>The label the member sees.</summary>
    public static string? Label(string? key) => key switch
    {
        "support-new" => "Open a support request",
        "support" => "Your support requests",
        "safety" => "Safety and support",
        "safety-advice" => "Safety advice",
        "report" => "Report a safety concern",
        "meeting-safety" => "Meeting safety",
        "community-guidelines" => "Community guidelines",
        "terms" => "Terms of use",
        "privacy" => "Privacy notice",
        _ => CaseId(key) is { } id ? $"Your support request #{id.ToString(CultureInfo.InvariantCulture)}" : null,
    };

    /// <summary>The label staff see when choosing (the member's own case is "Their support request").</summary>
    public static string? StaffLabel(string? key) =>
        CaseId(key) is { } id ? $"Their support request #{id.ToString(CultureInfo.InvariantCulture)}" : Label(key);

    private static long? CaseId(string? key) =>
        key is not null && key.StartsWith(CasePrefix, StringComparison.Ordinal)
        && long.TryParse(key.AsSpan(CasePrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
}
