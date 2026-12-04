namespace Swoovr.Contracts;

/// <summary>
/// Issue 818 (D539): social links and websites. Wire values: platforms by id (instagram, facebook, tiktok, snapchat,
/// linkedin, github, personal-website, company-website, youtube, threads, bluesky, x); visibility only-me, connections,
/// id-verified, everyone; status pending, approved, rejected, removed, disabled.
/// </summary>
public static class SocialLinkWire
{
    public const string Switch = "Profiles:SocialLinks:Enabled";
    public const string ReviewDays = "Profiles:SocialLinks:ReviewDays";
    /// <summary>Q222.2 A (owner, 3 December 2026): approved links are re-reviewed every 12 months. 0 turns periodic re-review off.</summary>
    public const int DefaultReviewDays = 365;
    /// <summary>Shown wherever a member adds a link (issue 818).</summary>
    public const string Disclosure = "External profiles and websites can show more about you than Swoovr does. Anyone who can see a link can open it. Swoovr staff check each link before it shows, but linking doesn't prove you own the account and doesn't give you a verification badge.";

    /// <summary>Platform ids and labels in display order, for staff screens (Swoovr.Checks holds them equal to the Domain matrix).</summary>
    public static readonly IReadOnlyList<(string Id, string Label)> Platforms =
    [
        ("instagram", "Instagram"), ("facebook", "Facebook"), ("tiktok", "TikTok"), ("snapchat", "Snapchat"), ("linkedin", "LinkedIn"), ("github", "GitHub"),
        ("personal-website", "Personal website"), ("company-website", "Company website"), ("youtube", "YouTube"), ("threads", "Threads"), ("bluesky", "Bluesky"), ("x", "X (Twitter)"),
    ];

    /// <summary>Staff reason codes and their staff labels (the member-safe wording stays in the Domain).</summary>
    public static readonly IReadOnlyList<(string Code, string Label)> Reasons =
    [
        ("adult-content", "Adult content"), ("scam", "Scam or fraud"), ("impersonation", "Impersonation"), ("unsafe-link", "Unsafe link"),
        ("commercial-promotion", "Selling or promotion"), ("cannot-inspect", "Private or can't be checked"), ("wrong-destination", "Not a profile of this kind"),
        ("other-policy", "Other policy breach"),
    ];
}

/// <summary>One mode a link is shown in, with who can see it there.</summary>
public sealed record SocialLinkModeView(string Mode, string Visibility);

/// <summary>A platform the member can use: which modes the matrix allows, and whether it needs ID Verified (websites).</summary>
public sealed record SocialPlatformView(string Id, string Label, string Kind, IReadOnlyList<string> Modes, bool NeedsIdVerified, bool Disabled);

/// <summary>The member's own link. Reason is member-safe text; staff notes are never sent.</summary>
public sealed record MySocialLinkView(Guid Id, string Platform, string Url, string? Handle, int Revision, string Status, string? Reason,
    IReadOnlyList<SocialLinkModeView> Modes, bool CanAppeal, bool AppealPending, DateTimeOffset SubmittedAt, DateTimeOffset? ReviewedAt);

public sealed record MySocialLinks(bool Enabled, bool IdVerified, IReadOnlyList<SocialPlatformView> Platforms, IReadOnlyList<MySocialLinkView> Links);

/// <summary>Add or change one platform's link. Modes must be chosen explicitly; each mode's visibility defaults by mode when omitted.</summary>
public sealed record SocialLinkUpdate(string? Value, IReadOnlyList<SocialLinkModeView>? Modes);

public sealed record SocialLinkAppeal(string? Text);

/// <summary>What a viewer sees: approved, eligible and authorised links only. Url is the approved destination.</summary>
public sealed record ProfileSocialLinkView(Guid Id, string Platform, string Label, string Kind, string Url, string? Handle);

/// <summary>Staff: one link in the review queue.</summary>
public sealed record StaffSocialLinkView(Guid Id, Guid AccountId, string? DisplayName, string Platform, string Url, int Revision, string Status,
    IReadOnlyList<SocialLinkModeView> Modes, DateTimeOffset SubmittedAt, DateTimeOffset? ReviewedAt, string? ReviewedBy, string? ReasonCode, bool Escalated,
    bool AppealPending, string? AppealText, int OpenReports, bool PlatformDisabled, bool DueForReview);

/// <summary>Issue 889: how many links in each view need a person, for this staff member (conflicts of interest excluded). Total counts
/// each link once, however many of the views it is in. Matches the queue's view filters.</summary>
public sealed record StaffSocialLinkCounts(int Waiting, int Appeals, int Reported, int Due, int Escalated, int Total);

public sealed record StaffSocialLinkDecisionView(string Action, int Revision, string? ReasonCode, string? Note, string Actor, DateTimeOffset At);
public sealed record StaffSocialRestrictionView(Guid Id, string Platform, string ReasonCode, string? Note, string CreatedBy, DateTimeOffset CreatedAt,
    DateTimeOffset? LiftedAt, string? LiftedBy, string? LiftReason);
/// <summary>Staff: one platform disabled for one member, with or without a link (Codex P2 on PR 885: reinstate never needs a link row).</summary>
public sealed record StaffSocialRestrictionRow(Guid AccountId, string? DisplayName, bool LinkExists, StaffSocialRestrictionView Restriction);
public sealed record StaffSocialReportView(Guid ReportId, Guid CaseId, string Category, string? Mode, int Revision, DateTimeOffset At);

public sealed record StaffSocialLinkDetail(StaffSocialLinkView Link, IReadOnlyList<StaffSocialLinkDecisionView> Decisions, IReadOnlyList<StaffSocialReportView> Reports,
    IReadOnlyList<StaffSocialRestrictionView> Restrictions, bool MayDecide, bool MayDecideAppeal);

/// <summary>approve, reject, remove or escalate; Revision must be the link's current one (a stale approval fails).</summary>
public sealed record SocialLinkDecisionRequest(string? Action, int Revision, string? ReasonCode, string? Note);
/// <summary>uphold or overturn, by someone other than the reviewer whose decision is appealed.</summary>
public sealed record SocialLinkAppealDecision(string? Outcome, int Revision, string? Note);
public sealed record SocialPlatformRestrictionRequest(string? ReasonCode, string? Note);
public sealed record SocialPlatformReinstateRequest(string? Reason);
public sealed record SocialPlatformState(string Platform, bool Disabled);
