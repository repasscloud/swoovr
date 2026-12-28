namespace Swoovr.Contracts;

// Staff access controls (internal policy §11, §15; procedure §5; #88). Admin API only, never on the member BFF allow-list.

/// <summary>Capability: identity-open or evidence-export (the `legal` role) or termination (admins). Purpose: 1–500 characters.</summary>
public sealed record AccessGrantRequest(string? Capability, string? Purpose);

public sealed record AccessGrantView(Guid Id, string Capability, string Purpose, DateTimeOffset GrantedAt, DateTimeOffset ExpiresAt, int Renewals, bool Active,
    DateTimeOffset? RevokedAt);

public sealed record SensitiveAccessView(long Sequence, DateTimeOffset At, Guid? Actor, string Action, string Resource, string? ResourceId, int Status);

/// <summary>Intact: the hash chain over the returned entries (newest last) is unbroken.</summary>
public sealed record SensitiveAccessLogView(List<SensitiveAccessView> Entries, bool Intact);

public sealed record StaffExclusionRequest(Guid StaffAccountId, Guid SubjectAccountId, string? Reason);

public sealed record StaffExclusionView(Guid StaffAccountId, Guid SubjectAccountId, string Reason, Guid CreatedBy, DateTimeOffset CreatedAt);

public sealed record ExportApprovalView(Guid Id, Guid HoldId, Guid RequestedBy, string Purpose, DateTimeOffset RequestedAt, Guid? ApprovedBy, DateTimeOffset? ApprovedAt,
    DateTimeOffset? UsedAt);

public sealed record StaffRevokeRequest(string? Reason);

/// <summary>KeycloakSignedOut is false when the staff realm has no service client to end Keycloak sessions; the API refuses them anyway.</summary>
public sealed record StaffRevokeResult(int RolesRemoved, int GrantsRevoked, bool KeycloakSignedOut);

/// <summary>Live application permissions for the current staff workspace. No provider roles or credentials.</summary>
/// <summary><c>AccountId</c> is the signed-in staff account, so Admin can link to "your staff account" (#347). NameReviewsWaiting
/// (#689) counts the open name reviews an Admin can decide; members still to act on their name aren't in it. BotHandoffsWaiting
/// (#813) counts bot handoffs waiting to be claimed that this Support or Admin member may see (a count only). SocialLinks
/// (#889) counts the social links needing a person, per view, for Support and Admin.</summary>
public sealed record StaffWorkspace(bool Business, bool MemberOperations, bool Administration, bool Legal, bool Root, Guid? AccountId = null, int? DobReviewsWaiting = null, int? EscalationsWaiting = null,
    int? PhotoVerifiedWaiting = null, int? NameReviewsWaiting = null, int? BotHandoffsWaiting = null, StaffSocialLinkCounts? SocialLinks = null,
    int? MeetupFeedbackWaiting = null, bool Billing = false)
{
    /// <summary>#797: Business and Billing on their own open no member, moderation, legal or staff page; Billing has its own look-up (D575).</summary>
    public bool HomeOnly => (Business || Billing) && !MemberOperations && !Administration && !Legal;
}
// Issue 839 (D543): MeetupFeedbackWaiting counts "something felt off" answers waiting for Trust & Safety that this member may see.
