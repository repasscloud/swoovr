using System.Text.RegularExpressions;

namespace Swoovr.Domain;

/// <summary>
/// Issue 818 (D539): one supported destination. Kind is "social" or "website". Modes is the owner-confirmed matrix row: a
/// mode not listed is refused everywhere, the API included.
/// </summary>
public sealed record SocialPlatform(string Id, string Label, string Kind, IReadOnlyList<string> Modes)
{
    public bool Website => Kind == SocialLinkPolicy.WebsiteKind;
    public bool Allows(string mode) => Modes.Contains(mode);
}

/// <summary>Issue 818: who may see a link in one mode. Nothing is shown in a mode the member didn't choose.</summary>
public enum SocialLinkVisibility { OnlyMe, Connections, IdVerified, Everyone }

/// <summary>
/// Issue 818: where a link stands. Pending: waiting for a human. Approved: a human approved this exact revision. Rejected:
/// refused with a reason. Removed: unpublished by staff after approval (a report, a re-review). Disabled is not a status:
/// it is the separate platform restriction (<see cref="SocialPlatformRestriction"/>).
/// </summary>
public enum SocialLinkStatus { Pending, Approved, Rejected, Removed }

/// <summary>
/// Issue 818 (D539): a member's link to one external profile or website, one per platform. The destination is stored only
/// canonicalised (<see cref="SocialLinkPolicy.Canonicalise"/>). Revision goes up whenever the destination changes; only an
/// approval of the current revision publishes it (ApprovedRevision == Revision and Status Approved).
/// </summary>
public sealed class SocialLink
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public string Platform { get; set; } = "";
    /// <summary>The canonical https URL (strictly validated for the platform).</summary>
    public string Url { get; set; } = "";
    /// <summary>The handle shown in accessible names (no @), or null for a website.</summary>
    public string? Handle { get; set; }
    public int Revision { get; set; } = 1;
    public SocialLinkStatus Status { get; set; }
    public int? ApprovedRevision { get; set; }
    public DateTimeOffset SubmittedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public Guid? ReviewedBy { get; set; }
    /// <summary>The structured reason for a rejection or removal (SocialLinkPolicy.Reasons); the member sees its member-safe text.</summary>
    public string? ReasonCode { get; set; }
    /// <summary>Escalated by a reviewer: only an admin decides it now.</summary>
    public bool Escalated { get; set; }
    /// <summary>The revision the member appealed, once (a second appeal of the same revision is refused).</summary>
    public int? AppealedRevision { get; set; }
    public DateTimeOffset? AppealedAt { get; set; }
    public string? AppealText { get; set; }
    /// <summary>The reviewer whose decision is under appeal: the appeal must be decided by someone else.</summary>
    public Guid? AppealAgainst { get; set; }
    public List<SocialLinkMode> Modes { get; set; } = [];
}

/// <summary>Issue 818: one mode the member chose for a link, with its own visibility (so defaults never conflict).</summary>
public sealed class SocialLinkMode
{
    public Guid LinkId { get; set; }
    public string ModeId { get; set; } = "";
    public SocialLinkVisibility Visibility { get; set; }
}

/// <summary>Issue 818: one staff decision, kept for prior-decision history. Note is staff-only and never shown to the member.</summary>
public sealed class SocialLinkDecision
{
    public Guid Id { get; set; }
    public Guid LinkId { get; set; }
    public Guid AccountId { get; set; }
    public string Platform { get; set; } = "";
    public int Revision { get; set; }
    /// <summary>approve, reject, remove, escalate, appeal-upheld, appeal-overturned.</summary>
    public string Action { get; set; } = "";
    public string? ReasonCode { get; set; }
    public string? Note { get; set; }
    public Guid ActorAccountId { get; set; }
    /// <summary>The authority the decision was made with: an admin's decision is only reviewed on appeal by another admin.</summary>
    public bool ByAdmin { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>
/// Issue 818: staff disabled one platform for one member, across all four modes, independently of any link. While it
/// stands, that platform's link is never shown and can't be added, changed, resubmitted or appealed; deleting the link
/// doesn't lift it. Reinstatement is a staff decision with a reason and never republishes anything by itself.
/// </summary>
public sealed class SocialPlatformRestriction
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public string Platform { get; set; } = "";
    public string ReasonCode { get; set; } = "";
    public string? Note { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LiftedAt { get; set; }
    public Guid? LiftedBy { get; set; }
    public string? LiftReason { get; set; }
}

public enum SocialLinkRefusal { None, UnknownPlatform, Invalid, NotHttps, WrongHost, Shortener, Credentials, QueryNotAllowed, TooLong, PlatformHost }

/// <summary>
/// Issue 818 (D539). CONFIRMED (owner): the platform × mode matrix, websites only for ID Verified members (checked when
/// saved, when published and when read), human approval of every destination before anyone else sees it. DEFAULT
/// (builder): the canonical forms, the reserved paths, the shortener list and refusing query strings on websites.
/// </summary>
public static class SocialLinkPolicy
{
    public const string SocialKind = "social", WebsiteKind = "website";
    public const string PersonalWebsite = "personal-website", CompanyWebsite = "company-website";
    /// <remarks>HandleMax fits the longest accepted handle (a Bluesky domain handle, up to 253 characters); the database columns use these constants.</remarks>
    public const int UrlMax = 300, HandleMax = 253, NoteMax = 1000, AppealMax = 1000, InputMax = 400;

    private static readonly string[] Every = [ConnectionModeIds.Dating, ConnectionModeIds.Friends, ConnectionModeIds.Activities, ConnectionModeIds.Business];

    /// <summary>CONFIRMED (issue 818 matrix): every platform and exactly the modes it may be shown in.</summary>
    public static readonly IReadOnlyList<SocialPlatform> Platforms =
    [
        new("instagram", "Instagram", SocialKind, Every),
        new("facebook", "Facebook", SocialKind, Every),
        new("tiktok", "TikTok", SocialKind, Every),
        new("snapchat", "Snapchat", SocialKind, [ConnectionModeIds.Dating, ConnectionModeIds.Friends, ConnectionModeIds.Activities]),
        new("linkedin", "LinkedIn", SocialKind, [ConnectionModeIds.Friends, ConnectionModeIds.Business]),
        new("github", "GitHub", SocialKind, [ConnectionModeIds.Business]),
        new(PersonalWebsite, "Personal website", WebsiteKind, [ConnectionModeIds.Friends, ConnectionModeIds.Activities, ConnectionModeIds.Business]),
        new(CompanyWebsite, "Company website", WebsiteKind, [ConnectionModeIds.Business]),
        new("youtube", "YouTube", SocialKind, Every),
        new("threads", "Threads", SocialKind, Every),
        new("bluesky", "Bluesky", SocialKind, Every),
        new("x", "X (Twitter)", SocialKind, Every),
    ];

    public static SocialPlatform? Find(string? id) => Platforms.FirstOrDefault(p => p.Id == id);

    /// <summary>The matrix: whether this platform may be enabled in this mode. Unknown platforms or modes: never.</summary>
    public static bool Allowed(string? platform, string? mode) => Find(platform) is { } p && mode is not null && p.Allows(mode);

    /// <summary>CONFIRMED: connections only in Dating, Friends and Activities; everyone authorised in Business.</summary>
    public static SocialLinkVisibility DefaultVisibility(string mode) => mode == ConnectionModeIds.Business ? SocialLinkVisibility.Everyone : SocialLinkVisibility.Connections;

    public static string Wire(SocialLinkVisibility v) => v switch
    {
        SocialLinkVisibility.OnlyMe => "only-me", SocialLinkVisibility.Connections => "connections", SocialLinkVisibility.IdVerified => "id-verified", _ => "everyone",
    };
    public static SocialLinkVisibility? Visibility(string? wire) => wire switch
    {
        "only-me" => SocialLinkVisibility.OnlyMe, "connections" => SocialLinkVisibility.Connections, "id-verified" => SocialLinkVisibility.IdVerified, "everyone" => SocialLinkVisibility.Everyone, _ => null,
    };
    public static string Wire(SocialLinkStatus s) => s switch
    {
        SocialLinkStatus.Pending => "pending", SocialLinkStatus.Approved => "approved", SocialLinkStatus.Rejected => "rejected", _ => "removed",
    };

    /// <summary>Only the current revision approved by a human is published.</summary>
    public static bool Published(SocialLink link) => link.Status == SocialLinkStatus.Approved && link.ApprovedRevision == link.Revision;

    /// <summary>
    /// The viewer's decision for one published link in one mode: the matrix, the publisher's ID Verified now for a website,
    /// the mode chosen with its visibility, and the audience. The caller has already shown the profile in that mode (blocks,
    /// hidden profiles and reach), and passes whether the two are connected in that mode now.
    /// </summary>
    public static bool Shows(SocialLink link, string mode, bool restricted, bool ownerIdVerified, bool self, bool connectedInMode, bool viewerIdVerified)
    {
        if (restricted || !Published(link) || Find(link.Platform) is not { } platform || !platform.Allows(mode)) return false;
        if (platform.Website && !ownerIdVerified) return false;
        if (link.Modes.FirstOrDefault(m => m.ModeId == mode) is not { } chosen) return false;
        if (self) return true;
        return chosen.Visibility switch
        {
            SocialLinkVisibility.Everyone => true,
            SocialLinkVisibility.Connections => connectedInMode,
            SocialLinkVisibility.IdVerified => viewerIdVerified,
            _ => false,
        };
    }

    /// <summary>Staff reasons (structured) and their member-safe wording. Staff notes are separate and never shown.</summary>
    public static readonly IReadOnlyList<(string Code, string Label, string Member)> Reasons =
    [
        ("adult-content", "Adult content", "This link leads to adult content, which isn't allowed on Swoovr profiles."),
        ("scam", "Scam or fraud", "This link looks like a scam or fraud."),
        ("impersonation", "Impersonation", "This link appears to belong to someone else."),
        ("unsafe-link", "Unsafe link", "This link isn't safe to open."),
        ("commercial-promotion", "Selling or promotion", "This link promotes selling or business in a mode where that isn't allowed."),
        ("cannot-inspect", "Private or can't be checked", "We couldn't check this link (it may be private or unavailable)."),
        ("wrong-destination", "Not a profile of this kind", "This link doesn't lead to a profile on the platform you chose."),
        ("other-policy", "Other policy breach", "This link breaks Swoovr's community guidelines."),
    ];
    public static bool ValidReason(string? code) => Reasons.Any(r => r.Code == code);
    public static string? MemberReason(string? code) => Reasons.FirstOrDefault(r => r.Code == code).Member;

    private static readonly Regex Space = new(@"[\s\p{C}\\]", RegexOptions.Compiled);

    /// <summary>Known link shorteners and redirectors (DEFAULT): never accepted as a destination.</summary>
    public static readonly IReadOnlySet<string> Shorteners = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "bit.ly", "bitly.com", "t.co", "tinyurl.com", "goo.gl", "ow.ly", "buff.ly", "is.gd", "v.gd", "rebrand.ly", "cutt.ly", "shorturl.at", "tiny.cc", "rb.gy",
        "t.ly", "s.id", "lnkd.in", "fb.me", "instagr.am", "youtu.be", "vm.tiktok.com", "vt.tiktok.com", "linktr.ee", "lnk.bio", "beacons.ai", "msha.ke", "l.facebook.com",
        "l.instagram.com", "href.li", "dlvr.it", "trib.al", "shorte.st", "adf.ly", "bl.ink", "short.io", "snip.ly",
    };

    /// <summary>Labels that belong to a supported platform: a website on one of their domains must use that platform instead.</summary>
    private static readonly string[] Brands = ["instagram", "facebook", "tiktok", "snapchat", "linkedin", "github", "youtube", "threads", "bsky", "bluesky", "twitter"];

    private sealed record Rule(string[] Hosts, Regex Path, Func<Match, (string Url, string Handle)> Canonical, Regex? Bare = null, Func<string, (string Url, string Handle)>? FromHandle = null);

    private static Regex R(string pattern) => new("^" + pattern + "$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> InstagramReserved = ["p", "reel", "reels", "explore", "accounts", "stories", "direct", "tv", "about", "legal", "developer", "web"];
    private static readonly HashSet<string> FacebookReserved = ["share", "sharer", "sharer.php", "login", "groups", "events", "watch", "marketplace", "pages", "story.php", "photo.php", "permalink.php", "help", "policies", "gaming", "reel", "l.php", "dialog", "plugins", "hashtag", "settings"];
    private static readonly HashSet<string> GithubReserved = ["login", "join", "settings", "about", "features", "marketplace", "sponsors", "orgs", "topics", "explore", "pricing", "search", "notifications", "pulls", "issues", "apps", "enterprise", "security", "site", "contact", "customer-stories", "collections", "trending", "codespaces", "new", "organizations", "users", "readme"];
    private static readonly HashSet<string> XReserved = ["home", "i", "intent", "share", "search", "explore", "settings", "login", "signup", "hashtag", "messages", "notifications", "compose", "tos", "privacy", "logout", "account"];

    private static readonly Dictionary<string, Rule> Rules = new()
    {
        ["instagram"] = new(["instagram.com", "www.instagram.com"], R(@"/([A-Za-z0-9._]{1,30})/?"),
            m => ($"https://www.instagram.com/{m.Groups[1].Value.ToLowerInvariant()}/", m.Groups[1].Value.ToLowerInvariant()), R(@"@?([A-Za-z0-9._]{1,30})"),
            h => ($"https://www.instagram.com/{h.ToLowerInvariant()}/", h.ToLowerInvariant())),
        ["facebook"] = new(["facebook.com", "www.facebook.com", "m.facebook.com"], R(@"/([A-Za-z0-9.]{5,50})/?"),
            m => ($"https://www.facebook.com/{m.Groups[1].Value}", m.Groups[1].Value), R(@"@?([A-Za-z0-9.]{5,50})"),
            h => ($"https://www.facebook.com/{h}", h)),
        ["tiktok"] = new(["tiktok.com", "www.tiktok.com"], R(@"/@([A-Za-z0-9._]{2,24})/?"),
            m => ($"https://www.tiktok.com/@{m.Groups[1].Value.ToLowerInvariant()}", m.Groups[1].Value.ToLowerInvariant()), R(@"@?([A-Za-z0-9._]{2,24})"),
            h => ($"https://www.tiktok.com/@{h.ToLowerInvariant()}", h.ToLowerInvariant())),
        ["snapchat"] = new(["snapchat.com", "www.snapchat.com"], R(@"/(?:add/|@)([A-Za-z][A-Za-z0-9._-]{2,14})/?"),
            m => ($"https://www.snapchat.com/add/{m.Groups[1].Value.ToLowerInvariant()}", m.Groups[1].Value.ToLowerInvariant()), R(@"@?([A-Za-z][A-Za-z0-9._-]{2,14})"),
            h => ($"https://www.snapchat.com/add/{h.ToLowerInvariant()}", h.ToLowerInvariant())),
        ["linkedin"] = new(["linkedin.com", "www.linkedin.com"], R(@"/(in|company)/([A-Za-z0-9-]{3,100})/?"),
            m => ($"https://www.linkedin.com/{m.Groups[1].Value}/{m.Groups[2].Value.ToLowerInvariant()}", m.Groups[2].Value.ToLowerInvariant())),
        ["github"] = new(["github.com", "www.github.com"], R(@"/([A-Za-z0-9](?:[A-Za-z0-9]|-(?=[A-Za-z0-9])){0,38})/?"),
            m => ($"https://github.com/{m.Groups[1].Value}", m.Groups[1].Value), R(@"@?([A-Za-z0-9](?:[A-Za-z0-9]|-(?=[A-Za-z0-9])){0,38})"),
            h => ($"https://github.com/{h}", h)),
        ["youtube"] = new(["youtube.com", "www.youtube.com", "m.youtube.com"], R(@"/(?:@([A-Za-z0-9._-]{3,30})|channel/(UC[A-Za-z0-9_-]{22}))/?"),
            m => m.Groups[1].Success ? ($"https://www.youtube.com/@{m.Groups[1].Value}", m.Groups[1].Value) : ($"https://www.youtube.com/channel/{m.Groups[2].Value}", m.Groups[2].Value),
            R(@"@([A-Za-z0-9._-]{3,30})"), h => ($"https://www.youtube.com/@{h}", h)),
        ["threads"] = new(["threads.net", "www.threads.net", "threads.com", "www.threads.com"], R(@"/@([A-Za-z0-9._]{1,30})/?"),
            m => ($"https://www.threads.com/@{m.Groups[1].Value.ToLowerInvariant()}", m.Groups[1].Value.ToLowerInvariant()), R(@"@?([A-Za-z0-9._]{1,30})"),
            h => ($"https://www.threads.com/@{h.ToLowerInvariant()}", h.ToLowerInvariant())),
        ["bluesky"] = new(["bsky.app"], R(@"/profile/((?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z][A-Za-z0-9-]{0,61}[A-Za-z0-9]|did:plc:[a-z2-7]{24})/?"),
            m => ($"https://bsky.app/profile/{m.Groups[1].Value.ToLowerInvariant()}", m.Groups[1].Value.ToLowerInvariant()),
            R(@"@?((?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z][A-Za-z0-9-]{0,61}[A-Za-z0-9]|did:plc:[a-z2-7]{24})"),
            h => ($"https://bsky.app/profile/{h.ToLowerInvariant()}", h.ToLowerInvariant())),
        ["x"] = new(["x.com", "www.x.com", "twitter.com", "www.twitter.com", "mobile.twitter.com", "mobile.x.com"], R(@"/([A-Za-z0-9_]{1,15})/?"),
            m => ($"https://x.com/{m.Groups[1].Value}", m.Groups[1].Value), R(@"@?([A-Za-z0-9_]{1,15})"), h => ($"https://x.com/{h}", h)),
    };

    private static bool Reserved(string platform, string handle) => platform switch
    {
        "instagram" => InstagramReserved.Contains(handle.ToLowerInvariant()),
        "facebook" => FacebookReserved.Contains(handle.ToLowerInvariant()),
        "github" => GithubReserved.Contains(handle.ToLowerInvariant()),
        "x" => XReserved.Contains(handle.ToLowerInvariant()),
        _ => false,
    };

    /// <summary>
    /// The strict canonical destination for a platform, from a handle (with or without @) or an https profile URL. Refuses
    /// any other scheme, credentials, ports, hosts outside the platform's exact list (no look-alikes or subdomain tricks),
    /// shorteners and redirectors, extra path segments, queries and fragments on profiles, reserved paths and anything
    /// over <see cref="UrlMax"/>. Websites: any public https domain name (never an IP address, a local or internal name, a
    /// shortener or a supported platform's domain), no query string, the fragment dropped; staff still review each one.
    /// </summary>
    public static (string? Url, string? Handle, SocialLinkRefusal Refusal) Canonicalise(string? platformId, string? input)
    {
        if (Find(platformId) is not { } platform) return (null, null, SocialLinkRefusal.UnknownPlatform);
        var value = input?.Trim() ?? "";
        if (value.Length == 0) return (null, null, SocialLinkRefusal.Invalid);
        if (value.Length > InputMax) return (null, null, SocialLinkRefusal.TooLong);
        if (Space.IsMatch(value)) return (null, null, SocialLinkRefusal.Invalid);
        var looksLikeUrl = value.Contains("://", StringComparison.Ordinal) || value.Contains('/') || platform.Website;
        if (!platform.Website && !looksLikeUrl)
        {
            var rule = Rules[platform.Id];
            if (rule.Bare?.Match(value) is not { Success: true } bare || rule.FromHandle is null) return (null, null, SocialLinkRefusal.Invalid);
            var handle = bare.Groups[1].Value;
            if (Reserved(platform.Id, handle)) return (null, null, SocialLinkRefusal.Invalid);
            var made = rule.FromHandle(handle);
            return made.Url.Length > UrlMax || made.Handle?.Length > HandleMax ? (null, null, SocialLinkRefusal.TooLong) : (made.Url, made.Handle, SocialLinkRefusal.None);
        }
        var schemeAt = value.IndexOf("://", StringComparison.Ordinal);
        if (schemeAt >= 0 && !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return (null, null, SocialLinkRefusal.NotHttps);
        if (schemeAt < 0)
        {
            // "javascript:", "data:", "mailto:" and the like have no "//": anything with a scheme-like prefix is refused.
            if (Regex.IsMatch(value, @"^[A-Za-z][A-Za-z0-9+.-]*:")) return (null, null, SocialLinkRefusal.NotHttps);
            value = "https://" + value;
        }
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return (null, null, SocialLinkRefusal.NotHttps);
        var authority = value[8..].Split('/', '?', '#')[0];
        if (uri.UserInfo.Length > 0 || authority.Contains('@')) return (null, null, SocialLinkRefusal.Credentials);
        if (!uri.IsDefaultPort) return (null, null, SocialLinkRefusal.Invalid);
        if (uri.HostNameType != UriHostNameType.Dns) return (null, null, SocialLinkRefusal.WrongHost);
        string host;
        try { host = uri.IdnHost.TrimEnd('.').ToLowerInvariant(); } catch (UriFormatException) { return (null, null, SocialLinkRefusal.WrongHost); }
        if (Shorteners.Contains(host)) return (null, null, SocialLinkRefusal.Shortener);
        if (platform.Website) return Website(uri, host);
        var platformRule = Rules[platform.Id];
        if (!platformRule.Hosts.Contains(host)) return (null, null, SocialLinkRefusal.WrongHost);
        if (uri.Query.Length > 1 && !(platform.Id == "instagram" && OnlyTracking(uri.Query))) return (null, null, SocialLinkRefusal.QueryNotAllowed);
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (path != uri.AbsolutePath && path.Contains('%')) return (null, null, SocialLinkRefusal.Invalid);
        if (platformRule.Path.Match(path) is not { Success: true } match) return (null, null, SocialLinkRefusal.Invalid);
        var (url, shown) = platformRule.Canonical(match);
        if (Reserved(platform.Id, shown)) return (null, null, SocialLinkRefusal.Invalid);
        return url.Length > UrlMax || shown?.Length > HandleMax ? (null, null, SocialLinkRefusal.TooLong) : (url, shown, SocialLinkRefusal.None);
    }

    /// <summary>Instagram's share sheet adds ?igsh=… or ?utm_source=…; those alone are dropped, anything else is refused.</summary>
    private static bool OnlyTracking(string query) => query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
        .All(p => p.StartsWith("igsh=", StringComparison.Ordinal) || p.StartsWith("igshid=", StringComparison.Ordinal) || p.StartsWith("utm_", StringComparison.Ordinal));

    private static (string? Url, string? Handle, SocialLinkRefusal Refusal) Website(Uri uri, string host)
    {
        var labels = host.Split('.');
        if (labels.Length < 2 || labels.Any(l => l.Length == 0 || l.Length > 63)) return (null, null, SocialLinkRefusal.WrongHost);
        var top = labels[^1];
        // Never local, internal, reserved or special-use names (RFC 6761/6762 and common internal suffixes).
        if (top is "localhost" or "local" or "internal" or "lan" or "home" or "corp" or "test" or "example" or "invalid" or "intranet" or "private" or "arpa" or "onion"
            || !Regex.IsMatch(top, "^(?:[a-z]{2,63}|xn--[a-z0-9-]{1,59})$")) return (null, null, SocialLinkRefusal.WrongHost);
        if (Brands.Contains(labels[^2])) return (null, null, SocialLinkRefusal.PlatformHost);
        if (Rules.Values.Any(r => r.Hosts.Contains(host)) || host.EndsWith(".bsky.social", StringComparison.Ordinal)) return (null, null, SocialLinkRefusal.PlatformHost);
        if (uri.Query.Length > 1) return (null, null, SocialLinkRefusal.QueryNotAllowed);
        var path = uri.AbsolutePath;
        var url = "https://" + host + (path == "/" ? "/" : path);
        return url.Length > UrlMax ? (null, null, SocialLinkRefusal.TooLong) : (url, null, SocialLinkRefusal.None);
    }

    /// <summary>The member-facing reason a destination can't be used.</summary>
    public static string Explain(SocialLinkRefusal refusal, SocialPlatform? platform) => refusal switch
    {
        SocialLinkRefusal.NotHttps => "Use an https:// link.",
        SocialLinkRefusal.WrongHost => platform is { Website: false } ? $"Use a link on {platform.Label} itself." : "Use a public website address.",
        SocialLinkRefusal.Shortener => "Use the full address, not a short or redirect link.",
        SocialLinkRefusal.Credentials => "Remove the sign-in details from the link.",
        SocialLinkRefusal.QueryNotAllowed => "Remove everything after the ? from the link.",
        SocialLinkRefusal.TooLong => "That link is too long.",
        SocialLinkRefusal.PlatformHost => "Add social profiles with their own platform, not as a website.",
        SocialLinkRefusal.UnknownPlatform => "That platform isn't supported.",
        _ => platform is { Website: false } ? $"Enter your {platform.Label} username or the link to your profile." : "Enter your website's address.",
    };

    /// <summary>Q222.2 A (D539): approved links are due for re-review every Profiles:SocialLinks:ReviewDays days (365 when unset); 0 turns it off.</summary>
    public static bool DueForReview(SocialLink link, int reviewDays, DateTimeOffset now) =>
        reviewDays > 0 && Published(link) && link.ReviewedAt is { } at && at <= now.AddDays(-reviewDays);

    /// <summary>Who may decide: Support or higher, Admin only once escalated; an appeal never by the reviewer it is against.</summary>
    public static bool MayDecide(bool admin, bool escalated) => admin || !escalated;
}
