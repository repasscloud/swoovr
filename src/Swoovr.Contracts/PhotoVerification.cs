namespace Swoovr.Contracts;

/// <summary>
/// D424/D427 (#530): the member's Photo Verified state. Available: the host offers it (off until Privacy Notice 0.22).
/// State: none, issued (Code and WrittenDate to write on paper, until CodeExpiresAt), submitted (waiting for a person),
/// verified (until VerifiedUntil), rejected (Reason in member words; they can try again while AttemptsLeft &gt; 0) or expired.
/// </summary>
public sealed record PhotoVerificationView(bool Available, string State, int AttemptsLeft, string? Code = null, DateOnly? WrittenDate = null,
    DateTimeOffset? CodeExpiresAt = null, DateTimeOffset? VerifiedAt = null, DateTimeOffset? VerifiedUntil = null, string? Reason = null, bool HasProfilePhoto = false,
    PhotoReverificationView? Reverification = null);

/// <summary>D424: ask for a code; Date is the member's own local date (it goes on the paper).</summary>
public sealed record PhotoVerificationCodeRequest(DateOnly Date);

/// <summary>D424: one request in the staff Photo Identified queue. Evidence is a short-lived staff link; ProfilePhotos are
/// the public profile photos the member had when they sent it, as member links.</summary>
public sealed record PhotoIdentifiedItem(Guid Id, Guid AccountId, string? DisplayName, string Code, DateOnly WrittenDate, DateTimeOffset SubmittedAt,
    string? Evidence, IReadOnlyList<PhotoView> ProfilePhotos, bool ProfilePhotosChanged);

/// <summary>D461 (#643): what the staff member's Photo Verified queue can't show them. Waiting: requests they can decide now.
/// Checking: requests still in the automatic photo checks (they join the queue when the checks finish). Hidden: requests
/// another staff member must decide, because of a conflict of interest with this staff member (D134/D146); a count only.</summary>
public sealed record PhotoVerifiedSummary(int Waiting, int Checking, int Hidden);

/// <summary>D424: approve, or reject with one of the reasons (PhotoVerificationPolicy.Reasons).</summary>
public sealed record PhotoIdentifiedDecision(string? Decision, string? Reason);

/// <summary>D546 (issue 836): Swoovr asked the member to verify their photos again. Private to the member: verify again by
/// DueAt (a new code and photo, as before) or appeal once. Reason is member wording. Appeal: null, "pending", "upheld" (the
/// request stands; DueAt may have moved) or "overturned" (never shown: the request then closes).</summary>
public sealed record PhotoReverificationView(DateTimeOffset DueAt, string Reason, string? Appeal, bool CanAppeal);

/// <summary>D546: the member's appeal of a reverification request (optional text, up to 2,000 characters).</summary>
public sealed record PhotoReverificationAppealRequest(string? Text);

/// <summary>D546: staff ask a member to verify again: a reason code (PhotoReverificationPolicy.Reasons) and the case it came from, if any.</summary>
public sealed record PhotoReverificationRequestBody(string? ReasonCode, Guid? CaseId = null);

/// <summary>D546: a reverification request as staff see it on the member's account page.</summary>
public sealed record PhotoReverificationAdminView(Guid Id, string State, string ReasonCode, Guid? CaseId, DateTimeOffset RequestedAt, DateTimeOffset DueAt,
    DateTimeOffset? ClosedAt, string? AppealStatus, DateTimeOffset? AppealedAt);

/// <summary>D546: one appeal waiting for a decision (Admin, Appeals, Photo Verified).</summary>
public sealed record PhotoReverificationAppealItem(Guid Id, Guid AccountId, string ReasonCode, string? Text, DateTimeOffset AppealedAt, DateTimeOffset DueAt);

/// <summary>D546: "uphold" (the request stands) or "overturn" (the request is withdrawn and the badge stays).</summary>
public sealed record PhotoReverificationAppealDecision(string? Outcome);

/// <summary>D546: staff send a published profile photo to the photo review queue: "outdated" or "misleading", and the case, if any.</summary>
public sealed record MediaFlagRequest(string? Reason, Guid? CaseId = null);

/// <summary>D546 (issue 836): staff labels for reverification reasons and photo review flags (the API holds the codes and the
/// member wording in PhotoReverificationPolicy; Swoovr.Checks keeps the two in step).</summary>
public static class PhotoReverificationLabels
{
    public const int GraceDays = 14;
    public static readonly IReadOnlyList<(string Code, string Label)> Reasons =
    [
        ("photo-report", "A photo on the profile was reported"), ("impersonation-report", "An impersonation or stolen-photo report"),
        ("photos-may-be-outdated", "The profile photos may no longer show the member"), ("other", "Other risk signal"),
    ];
    public static readonly IReadOnlyList<(string Code, string Label)> Flags = [("outdated", "May no longer show the member"), ("misleading", "May be misleading or not the member")];
    public static string Reason(string? code) => Reasons.FirstOrDefault(r => r.Code == code).Label ?? code ?? "";
    public static string Flag(string? code) => Flags.FirstOrDefault(r => r.Code == code).Label ?? code ?? "";
}
