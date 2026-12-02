using Swoovr.Contracts;

namespace Swoovr.Client;

/// <summary>Issue 818 (D539): the words around social links and websites, shared by the profile header and the editor.</summary>
public static class SocialLinkText
{
    /// <summary>The accessible name and tooltip: platform, handle and that it opens in a new tab ("Personal website" / "Company website").</summary>
    public static string Name(ProfileSocialLinkView link) =>
        (link.Kind == "website" || string.IsNullOrEmpty(link.Handle) ? link.Label : $"{Short(link)}: {Handle(link)}") + " (opens in a new tab)";

    /// <summary>"Instagram", "X", "personal website".</summary>
    public static string Short(ProfileSocialLinkView link) => link.Kind == "website" ? link.Label.ToLowerInvariant() : link.Platform == "x" ? "X" : link.Label;

    private static string Handle(ProfileSocialLinkView link) => link.Platform is "linkedin" or "facebook" || link.Handle!.StartsWith("UC", StringComparison.Ordinal) && link.Platform == "youtube"
        ? link.Handle! : "@" + link.Handle;

    public static string Visibility(string wire) => wire switch
    {
        "only-me" => "Only me",
        "connections" => "Connections in this mode",
        "id-verified" => "ID Verified members",
        _ => "Everyone who can see my profile in this mode",
    };

    public static readonly IReadOnlyList<string> Visibilities = ["connections", "id-verified", "everyone", "only-me"];

    public static string Status(string status) => status switch
    {
        "pending" => "Waiting for review",
        "approved" => "Approved",
        "rejected" => "Not approved",
        "removed" => "Removed by Swoovr",
        "disabled" => "Turned off by Swoovr",
        _ => status,
    };

    public static string Placeholder(SocialPlatformView platform) => platform.Id switch
    {
        "linkedin" => "https://www.linkedin.com/in/your-name",
        "bluesky" => "you.bsky.social",
        "youtube" => "@yourchannel",
        "personal-website" or "company-website" => "https://example.com",
        _ => "@username or profile link",
    };

    /// <summary>
    /// Codex P2 on PR 885 (D539 DEFAULT): a disabled platform is questioned through a Support request, filled in and editable
    /// (Account standing appeals cover sanctions only). Only the platform's name goes in the link, never an address.
    /// </summary>
    public static string DisabledHelpHref(string label) =>
        $"/me/support/new?subject={Uri.EscapeDataString($"Review: {label} turned off on my profile")}&body={Uri.EscapeDataString($"Swoovr turned {label} off for my profile. I'd like someone to review this.")}";
}
