namespace Swoovr.Contracts;

/// <summary>
/// Set reasons for staff account actions (#190, D323): stable wire codes with their admin labels. The API accepts only
/// these codes; the label is what staff pick from. Free text is an optional internal note, never the primary reason.
/// </summary>
public static class AccountReasons
{
    public sealed record Reason(string Code, string Label);

    public static readonly IReadOnlyList<Reason> Warn =
    [
        new("explicit-content", "Unsolicited explicit content"), new("harassment", "Harassment or abuse"), new("spam-scam", "Spam or scam behaviour"),
        new("misleading-profile", "Misleading profile"), new("hate-speech", "Hateful conduct"), new("other-breach", "Other Community Guidelines breach"),
    ];
    public static readonly IReadOnlyList<Reason> Restrict =
    [
        new("repeated-reports", "Repeated reports"), new("spam-scam", "Spam or scam behaviour"), new("harassment", "Harassment or abuse"),
        new("pending-investigation", "Pending investigation"), new("explicit-content", "Unsolicited explicit content"),
    ];
    public static readonly IReadOnlyList<Reason> Suspend =
    [
        new("serious-breach", "Serious policy breach"), new("pending-investigation", "Pending investigation"), new("suspected-compromise", "Suspected account compromise"),
        new("safety-risk", "Risk to member safety"),
    ];
    public static readonly IReadOnlyList<Reason> Terminate =
    [
        new("severe-breach", "Severe or repeated breach"), new("underage", "Underage account"), new("fraud-impersonation", "Fraud or impersonation"),
        new("legal-requirement", "Legal requirement"),
    ];
    public static readonly IReadOnlyList<Reason> Lift =
    [
        new("appeal-upheld", "Appeal upheld"), new("applied-in-error", "Applied in error"), new("investigation-closed", "Investigation closed"), new("review-complete", "Review complete"),
    ];
    public static readonly IReadOnlyList<Reason> Lock =
    [
        new("suspected-compromise", "Suspected account compromise"), new("security-incident", "Security incident"),
        new("trust-safety-investigation", "Trust & Safety investigation"), new("legal-restriction", "Legal restriction"),
        new("administrative", "Administrative restriction"),
    ];
    public static readonly IReadOnlyList<Reason> Unlock =
    [
        new("identity-confirmed", "Member identity confirmed"), new("investigation-closed", "Investigation closed"), new("applied-in-error", "Applied in error"),
        new("legal-cleared", "Legal restriction cleared"),
    ];
    public static readonly IReadOnlyList<Reason> VerifyApply =
    [
        new("staff-document-check", "Identity confirmed by staff from an approved document"), new("provider-outage", "Provider result confirmed during an outage"),
        new("staff-selfie-check", "Selfie confirmed by staff"),
    ];
    public static readonly IReadOnlyList<Reason> VerifyRevoke =
    [
        new("evidence-invalid", "Evidence no longer valid"), new("applied-in-error", "Applied in error"), new("fraud-impersonation", "Fraud or impersonation"),
        new("member-request", "Member request"),
    ];
    /// <summary>
    /// D476 (Q199, #656): reasons for a manual Photo Verified. It is a comparison of the member with their public profile
    /// photos, so no ID reason ("confirmed from an approved document") is offered or accepted for it.
    /// </summary>
    public static readonly IReadOnlyList<Reason> PhotoApply =
    [
        new("staff-live-photo-check", "Staff compared the profile photos with the member in a live check"),
        new("photo-review-corrected", "Photo check decided in error, corrected by staff"),
        new("photo-check-outage", "Photo check confirmed by staff while the photo check was unavailable"),
    ];
    public static readonly IReadOnlyList<Reason> PhotoRevoke =
    [
        new("photos-no-longer-match", "Profile photos no longer match the member"), new("photo-record-corrected", "Photo check record corrected"),
        new("applied-in-error", "Applied in error"), new("fraud-impersonation", "Fraud or impersonation"), new("member-request", "Member request"),
    ];
    /// <summary>D476: the reasons for one staff override, by badge wire value ("photoVerified" or "idVerified"); none for another.</summary>
    public static IReadOnlyList<Reason> ForOverride(string? badge, bool apply) => badge switch
    {
        "photoVerified" => apply ? PhotoApply : PhotoRevoke,
        "idVerified" => apply ? VerifyApply : VerifyRevoke,
        _ => [],
    };
    public static readonly IReadOnlyList<Reason> GrantComp =
    [
        new("beta-tester", "Beta tester"), new("founder-programme", "Founder programme"), new("service-recovery", "Service recovery"),
        new("partner-press", "Partner or press"), new("staff-contractor", "Staff or contractor"),
    ];
    public static readonly IReadOnlyList<Reason> RevokeComp =
    [
        new("granted-in-error", "Granted in error"), new("programme-ended", "Programme ended"), new("policy-breach", "Policy breach"), new("member-request", "Member request"),
    ];
    public static readonly IReadOnlyList<Reason> StaffOn = [new("joined-staff", "Joined RePass Cloud staff"), new("contractor", "Contractor engagement")];
    public static readonly IReadOnlyList<Reason> StaffOff = [new("left-company", "Left the company"), new("applied-in-error", "Applied in error"), new("role-change", "Role change")];

    public static IReadOnlyList<Reason> ForAction(string action) => action switch
    {
        "warn" => Warn, "restrict" => Restrict, "suspend" => Suspend, "terminate" => Terminate, _ => [],
    };
    public static bool Valid(IReadOnlyList<Reason> list, string? code) => code is not null && list.Any(r => r.Code == code);
    public static string Label(string? code) =>
        new[] { Warn, Restrict, Suspend, Terminate, Lift, Lock, Unlock, VerifyApply, VerifyRevoke, PhotoApply, PhotoRevoke, GrantComp, RevokeComp, StaffOn, StaffOff }
            .SelectMany(l => l).FirstOrDefault(r => r.Code == code)?.Label ?? code ?? "";
}

/// <summary>
/// What the signed-in staff member may do on this account (#190, D322). The admin app only shows or disables controls with
/// it; every action is still authorised by its own endpoint. Bot (D483, #683): the account page's Bot section, Admin only.
/// </summary>
public sealed record AccountPermissionsView(string Role, bool Warn, bool Restrict, int MaxRestrictionDays, bool Suspend, bool Terminate,
    bool Verify, bool Membership, bool StaffBadge, bool Lock, bool LegalLock, bool InspectMedia, bool Conversations, bool EditLocation, bool Bot = false);

public sealed record AccountLockRequest(string ReasonCode, string? CaseReference, int? Days, string? Note);
public sealed record AccountUnlockRequest(string ReasonCode, string? Note);
public sealed record AccountLockView(Guid Id, string ReasonCode, string CaseReference, DateTimeOffset CreatedAt, string CreatedByRole,
    DateTimeOffset? ExpiresAt, DateTimeOffset? RemovedAt, string? RemovedReason, bool Active);

public sealed record VerificationOverrideRequest(string Badge, bool Apply, string ReasonCode, string? Note)
{
    /// <summary>
    /// Issue 692 (DEFAULT, as D471's written reason): applying ID Verified or Photo Verified by hand needs a note of what was
    /// checked, 10 to 1,000 characters once trimmed. A revoke's note stays optional (up to 1,000).
    /// </summary>
    public const int NoteMin = 10, NoteMax = 1000;
    public static bool NoteValid(bool apply, string? note)
    {
        var length = note?.Trim().Length ?? 0;
        return length <= NoteMax && (!apply || length >= NoteMin);
    }
}
/// <summary>Note is the written reason of a founding change (#665), sent to Admins only.</summary>
public sealed record VerificationOverrideView(Guid Id, string Badge, bool Applied, string ReasonCode, DateTimeOffset At, string ByRole, string? Note = null);
/// <summary>#665 (D471): Founding is the founding flag, FounderPlace its place and FoundingManual whether a staff grant set it.</summary>
public sealed record VerificationStateView(string PhotoStatus, bool PhotoManual, DateTimeOffset? PhotoCheckedAt, string IdStatus, bool IdManual,
    DateTimeOffset? IdCheckedAt, IReadOnlyList<VerificationOverrideView> History, bool Founding = false, int? FounderPlace = null,
    DateTimeOffset? FoundingSince = null, bool FoundingManual = false, PhotoReverificationAdminView? Reverification = null, bool ReverificationAvailable = false);

/// <summary>#665 (D471): an Admin grants (Grant true) or removes founding membership with a written reason of 10 to 500 characters.</summary>
public sealed record FoundingMemberRequest(bool Grant, string? Reason)
{
    /// <summary>The reason's length after trimming; the API's FoundingReason enforces the same limits (a check keeps them equal).</summary>
    public const int ReasonMin = 10, ReasonMax = 500;
}
/// <summary>The result: Changed is false when the account already was (or wasn't) a founding member.</summary>
public sealed record FoundingMemberView(bool Founding, int? Place, bool Changed, bool EmailSent);

/// <summary>Contact and sign-in facts for staff (#190 §9): email and mobile are masked by the API, never sent whole.</summary>
public sealed record AccountContactView(string? EmailMasked, string? MobileMasked, DateTimeOffset? MobileVerifiedAt, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt);

public sealed record StaffBadgeRequest(bool On, string ReasonCode);
public sealed record EntitlementRevoke(string ReasonCode);
