namespace Swoovr.Contracts;

/// <summary>
/// D489 (DEFAULT, #721): the SW- report reference as staff type it into a search box. Mirrors the authoritative Domain
/// <c>SupportReference</c> format (Swoovr.Checks asserts they agree); the API alone decides what a reference finds.
/// </summary>
public static class SupportReferenceFormat
{
    public const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    public const int Length = 6;

    /// <summary>
    /// Whether search text was typed as a reference: "SW" then six letters or digits (any case, spaces or dashes), even when
    /// a character isn't in the alphabet (a typo such as O for 0). Such text is looked up by the API, never filtered as a name.
    /// </summary>
    public static bool Attempt(string? text)
    {
        var compact = new string((text ?? "").Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray()).ToUpperInvariant();
        return compact.StartsWith("SW", StringComparison.Ordinal) && compact.Length == 2 + Length && compact[2..].All(char.IsAsciiLetterOrDigit);
    }
}

/// <summary>A report category (D131) as members see it: id, label and nothing about priority handling.</summary>
/// <summary>A report reason. Attachments (Q212, D517): whether report images can be added right now. PhotoClaims (issue 840,
/// D537): a dedicated impersonation reason, on which the reporter may point to photos on the reported profile.</summary>
public sealed record ReportCategoryView(string Id, string Label, bool Attachments = false, bool PhotoClaims = false);

/// <summary>
/// A member's report (D131). SubjectType is "profile", "request", "bot", "conversation", "message" or (issue 467) "photo"
/// ("album" arrives with that feature); SubjectId is the profile's public id, the request, conversation or message id, or
/// the reported profile photo's id. Text is optional, up to 2,000 characters. Block also blocks the person in the same step.
/// </summary>
/// Serious incidents (D190) add Police ("contacted", "will-contact" or "not-now"), an optional PoliceReference (up to 100
/// characters, kept encrypted) and MessageIds: up to 20 messages from the reported conversation chosen as evidence.
/// Issue 818 (D539): a "socialLink" report names the link's id and the Mode it was seen in.
/// D499 (#86): AttachmentIds names up to 3 images the reporter uploaded first (`POST /api/me/report-attachments`) in the last
/// 24 hours; they are seen only by Swoovr's safety team, never by the reported member.
/// Issue 840 (D537): PhotoIds, on a dedicated impersonation reason only, points to up to 20 photos shown on the reported
/// member's profile that the reporter says are theirs or someone else's. Ids only: nothing new is uploaded, and the reported
/// member is never told who reported them or which photos were named.
public sealed record NewReport(string SubjectType, string SubjectId, string Category, string? Text, bool Block, string? Police = null,
    string? PoliceReference = null, List<Guid>? MessageIds = null, Guid? MeetingSafetySessionId = null, List<Guid>? AttachmentIds = null,
    List<Guid>? PhotoIds = null, string? Mode = null);

/// <summary>
/// D499 (#86): a reporter's own image for a report, as they see it: only its id and state ("checking", "ready" or
/// "unusable"). Never a link: the reporter keeps their own preview, and nobody but staff on the case can load the image.
/// </summary>
public sealed record ReportAttachmentView(Guid Id, string State);

/// <summary>
/// What the reporter sees (D131): submitted, underReview, reviewed or closed. Outcome (D190) appears once closed:
/// "actionTaken" or "noBreachFound", never which action. Serious marks a Serious Safety Incident report. Reference (D487,
/// issue 719) is the report's support reference (SW-XXXXXX), returned when it is made so the confirmation can show it.
/// </summary>
public sealed record MyReportView(Guid Id, string SubjectType, string Category, string Status, DateTimeOffset CreatedAt, string? Outcome = null, bool Serious = false, string? Reference = null);

/// <summary>
/// Someone the member has dealt with (D190: reporting stays available after a block, disconnect or deletion): a
/// conversation or request to report through, the name they knew (or "Deleted member"), and the state now:
/// connected, pending, blocked, disconnected, ended, declined or deleted. LastInteractionAt (issue 217) is the latest
/// message, answer or ending, else Since; the list comes newest first.
/// </summary>
public sealed record SafetyPerson(string SubjectType, Guid SubjectId, string Name, string State, DateTimeOffset Since, DateTimeOffset? LastInteractionAt = null);

/// <summary>
/// A notice about an action on the member's own account (D135). Sanction details are the member's own: the kind, the
/// staff-written reason, when it ends, what it restricts, and whether (and how) it may be appealed.
/// </summary>
public sealed record NoticeView(Guid Id, string Kind, DateTimeOffset CreatedAt, bool Read, SanctionNoticeView? Sanction);
public sealed record SanctionNoticeView(Guid Id, string Kind, string Reason, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, bool Live,
    bool HideFromDiscovery, bool NoNewRequests, bool NoMessages, bool CanAppeal, string? AppealStatus);
public sealed record NewAppeal(Guid SanctionId, string? Text);
public sealed record AppealView(Guid Id, Guid SanctionId, string Status, DateTimeOffset CreatedAt);

/// <summary>The member's effective plan from the entitlement service (D151): tier, where it comes from and until when.</summary>
public sealed record PlanView(string Tier, string? Source, DateTimeOffset? EndsAt, bool Complimentary);

// Staff views (admin API, D136). Ids and the minimum needed to decide; never email, tokens or verification evidence.

/// <param name="SystemFlag">Set on a case Swoovr opened itself: "returning-terminated" (D171).</param>
/// <param name="MatchSignals">D465: returning-member matches on this case ("identity", "phone", "email").</param>
/// <param name="Impersonation">Issue 840 (D537): a report on the case gave an impersonation or fake-profile reason.</param>
public sealed record CaseSummaryView(Guid Id, Guid SubjectAccountId, string? SubjectName, string Status, string Queue, string Priority,
    int Reports, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, bool AwaitingAcknowledgement, string? SystemFlag = null, IReadOnlyList<string>? MatchSignals = null,
    bool AwaitingSignOff = false, Guid? AssignedTo = null, bool Impersonation = false);
/// <summary>D187: an account that used a contact value, and when (never the value itself).</summary>
public sealed record ContactHistoryHit(Guid AccountId, DateTimeOffset? ValidFrom, DateTimeOffset ValidUntil, string Reason);

/// <summary>D187: the account holding the value now (if any) and the accounts that held it before.</summary>
public sealed record ContactHistoryResult(Guid? CurrentAccountId, IReadOnlyList<ContactHistoryHit> Previous);

/// <param name="SupportReference">D489 (#721): the member-facing SW- reference, so staff can match what the member reads out.</param>
/// <param name="Attachments">D499 (#86): the reporter's images, in order, with their state now (checking, ready, flagged,
/// withheld or removed). Only ready and flagged ones can be opened, through the case view with a recorded purpose.</param>
public sealed record CaseReportView(Guid Id, Guid ReporterAccountId, string SubjectType, string SubjectRef, string Category, string Priority,
    string? Text, DateTimeOffset CreatedAt, string? Police = null, string? SupportReference = null, IReadOnlyList<CaseReportAttachmentView>? Attachments = null);
/// <summary>D499 (#86): one report image on a case, for staff: its media id, position (1–3) and state.</summary>
public sealed record CaseReportAttachmentView(Guid MediaId, int Position, string State);
public sealed record CaseEvidenceView(Guid ReportId, string Kind, string Snapshot, DateTimeOffset CapturedAt);
public sealed record SanctionView(Guid Id, Guid AccountId, Guid? CaseId, string Kind, string Reason, DateTimeOffset StartsAt, DateTimeOffset? EndsAt,
    bool HideFromDiscovery, bool NoNewRequests, bool NoMessages, Guid CreatedBy, string CreatedByRole, DateTimeOffset? LiftedAt, bool Live,
    string? ReasonCode = null, string? InternalNote = null, bool NoPhotoUploads = false);
public sealed record CaseDetailView(CaseSummaryView Case, bool StaffAffiliatedSubject, IReadOnlyList<CaseReportView> Reports,
    IReadOnlyList<CaseEvidenceView> Evidence, IReadOnlyList<SanctionView> Sanctions, DateTimeOffset? EvidencePurgedAt = null,
    bool SignOffRequired = false, CaseSignOffView? SignOff = null, bool CanApprove = false, bool CanReject = false);
/// <summary>
/// Q207 (D522): a decision proposed on a case about staff. It takes effect once an admin (adminApprovedBy) and the Trust
/// and Safety Leader (leaderApprovedBy) have approved it, neither of them the proposer. State: proposed, approved, rejected.
/// Everything the approval runs is shown: what a restriction records, the termination reporting choice, the reason code and
/// the internal note (PR 858 review).
/// </summary>
public sealed record CaseSignOffView(Guid Id, string Action, string? Reason, int? Days, Guid ProposedBy, DateTimeOffset ProposedAt,
    Guid? AdminApprovedBy, Guid? LeaderApprovedBy, string State, Guid? RejectedBy, DateTimeOffset? DecidedAt,
    bool HideFromDiscovery = false, bool NoNewRequests = false, bool NoMessages = false, bool NoPhotoUploads = false,
    ModerationReportingChoice? Reporting = null, string? ReasonCode = null, string? Note = null);

/// <summary>
/// A staff action (D133): "dismiss", "warn", "restrict", "suspend" or "terminate", with a reason (required except to
/// dismiss), days for a restriction (up to 30) or suspension (up to 90), and what a restriction covers.
/// </summary>
public sealed record ModerationActionRequest(string Action, string? Reason, int? Days, bool HideFromDiscovery, bool NoNewRequests, bool NoMessages, ModerationReportingChoice? Reporting=null,
    string? ReasonCode=null, string? Note=null, bool NoPhotoUploads=false);
public sealed record LiftRequest(string? Reason);
/// <summary>"uphold" or "overturn" (D135).</summary>
public sealed record AppealDecision(string Outcome);
public sealed record AppealAdminView(Guid Id, Guid SanctionId, Guid AccountId, string SanctionKind, string? Text, string Status,
    DateTimeOffset CreatedAt, Guid? DecidedBy, DateTimeOffset? DecidedAt);

public sealed record StaffLinkRequest(Guid? MemberAccountId);
public sealed record StaffLinkView(Guid StaffAccountId, Guid MemberAccountId, DateTimeOffset LinkedAt);
/// <summary>D150: an admin lets a member move their home city into another market now, with a reason (audited, never shown publicly).</summary>
public sealed record HomeMoveOverride(string? Reason);

public sealed record EntitlementGrant(string Tier, DateTimeOffset? StartsAt, DateTimeOffset EndsAt, string Reason, string? Note = null);
public sealed record EntitlementChange(string? Tier, DateTimeOffset? EndsAt, string? Reason);
public sealed record EntitlementView(Guid Id, string Tier, string Source, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, string Reason,
    Guid? GrantedBy, DateTimeOffset CreatedAt, DateTimeOffset? RevokedAt, bool Valid, string? Note = null, string? RevokedReason = null);

/// <summary>One account as staff see it in the admin app (D136).</summary>
public sealed record AccountAdminSummary(Guid Id, string Realm, string Status, string? DisplayName, string? AgeStatus, string? IdStatus,
    bool CanRequestIdVerification, bool Bot, bool Employee, bool Founder, string? HomeMarket, DateTimeOffset? HomeMarketMovedAt, string Plan,
    IReadOnlyList<SanctionView> Sanctions, IReadOnlyList<EntitlementView> Entitlements, int OpenCases, bool DateOfBirthVerified = false,
    HomeCityCheckAdminView? HomeCityCheck = null, string DobCheck = "none",
    DateTimeOffset? IdentityOnFileSince = null, string? IdentityIssuingCountry = null,int? Age=null, DateTimeOffset? FoundingPlusEndsAt = null);

public sealed record StaffAgeAssurance(Guid AccountId,int? Age,bool DateOfBirthPresent,bool DateOfBirthVerified,string AgeAssurance);
public sealed record StaffDateOfBirth(DateOnly? DateOfBirth,bool Verified);
/// <param name="RequestsPaused">D534 (issue 833): the member paused new requests in this mode.</param>
/// <param name="Paused">D535 (issue 832): the member paused this whole mode.</param>
public sealed record StaffModePreview(string Id,string Label,bool Enabled,bool Visible,ProfileCard? PublicProfile,IReadOnlyList<PhotoView> Photos,bool RequestsPaused=false,bool Paused=false);
public sealed record StaffCaseLink(Guid Id,string Status);
public sealed record StaffProfilePreview(Guid AccountId,IReadOnlyList<StaffModePreview> Modes,IReadOnlyList<StaffCaseLink> Cases,bool CanInspectPrivatePhotos);
public sealed record StaffProfilePhoto(Guid Id,string State,DateTimeOffset CreatedAt,IReadOnlyList<string> Scopes,IReadOnlyList<string>? MainScopes=null);
public sealed record StaffActionEntry(long Id,DateTimeOffset At,string Action, string? VerificationMethod = null);
public sealed record StaffActionPage(IReadOnlyList<StaffActionEntry> Items,long? NextCursor);

/// <summary>D191: opening a verified identity record needs the `legal` role and a recorded purpose (up to 500 characters).</summary>
public sealed record IdentityAccessRequest(string? Purpose);

/// <summary>D191: the record as kept: legal names, the document's date of birth, type, issuing country (ISO alpha-3) and expiry.</summary>
public sealed record VerifiedIdentityView(Guid AccountId, string? FirstName, string? LastName, DateOnly? DateOfBirth, string? DocumentType, string? IssuingCountry,
    DateOnly? ExpiryDate, string? Method, DateTimeOffset VerifiedAt, string SessionId, DateTimeOffset? RetainUntil);

/// <summary>D166: a manual date-of-birth review in the admin queue. Never either date: the admin reads the document's in Didit's console.</summary>
public sealed record DobReviewView(Guid Id, Guid AccountId, string? DisplayName, string Reason, DateTimeOffset CreatedAt, DateTimeOffset? ResolvedAt, string? Outcome,
    string? FirstName = null, string? LastName = null, string? DiditSessionId = null, string? ResolutionNote = null, string? ResolvedByName = null, EscalationView? Escalation = null, bool IdImage = false, bool IdApproved = false, DateTimeOffset? ChangedAt = null);
/// <summary>Issue 455 (D404): internal, never shown to the member. CanResolve: an admin who didn't raise it.</summary>
public sealed record EscalationView(Guid Id, Guid AccountId, string? DisplayName, Guid? DobReviewId, string Reason, string RaisedBy, DateTimeOffset CreatedAt,
    string? ResolvedBy = null, DateTimeOffset? ResolvedAt = null, string? ResolutionNote = null, bool CanResolve = false);
public sealed record EscalationRequest(string? Reason);
public sealed record EscalationResolution(string? Note);
/// <summary>The account's open escalation, or none.</summary>
public sealed record EscalationState(EscalationView? Open);
/// <summary>Issue 456 (D403): Admin with live "didit-decision-open" access and a recorded purpose. Only for an open date of birth review (D413): ReviewId, or otherwise the account's.</summary>
/// <param name="Reason">Issue 535 (D425): an <see cref="IdentityAccessReasons"/> code. With it, Purpose is optional detail.</param>
/// <param name="NameReviewId">Issue 689: an open name review instead (D429): the member's latest approved check is read, to compare the name on the ID.</param>
public sealed record DiditDecisionRequest(string? Purpose, Guid? ReviewId = null, string? Reason = null, Guid? NameReviewId = null);
/// <summary>Result: available, gone (Didit no longer has it) or unavailable. Read live and never stored.</summary>
/// <param name="ReviewReason">Issue 506 (D416): why the review is open after this read; null when nothing was read.</param>
public sealed record StaffDiditDecision(string Result, string? Status, IReadOnlyList<StaffDiditDocument> Documents, string? ReviewReason = null);
/// <summary>Name is the name on the ID (issue 506), shown live and never stored. NameMatches and SameDate compare with the member's registered name and saved date; null when either side is missing.</summary>
public sealed record StaffDiditDocument(string Status, string? DocumentType, string? IssuingCountry, DateOnly? DateOfBirth, bool? NameMatches, bool? SameDate, string? Name = null);
/// <summary>Issue 488 (D413): Admin with live "id-image-open" access, a recorded purpose and an open date of birth review.</summary>
/// <param name="Reason">Issue 535 (D425): required, one of <see cref="IdentityAccessReasons.IdDocument"/>. Purpose is optional detail (required for Other).</param>
public sealed record IdImageRequest(string? Purpose, Guid ReviewId, string? Reason = null);
/// <summary>Result: available, gone, unavailable, none (no document image), hostNotAllowed (Swoovr isn't set up for the image host, issue 535) or refused (too large, or not a JPEG, PNG or WebP). Read live and never stored.</summary>
/// <param name="Host">Issue 709: for hostNotAllowed, the host Didit used, so the admin sees what to approve; otherwise null.</param>
public sealed record StaffIdImages(string Result, IReadOnlyList<StaffIdImage> Images, string? Host = null);
public sealed record StaffIdImage(string Side, string ContentType, byte[] Data);
/// <summary>ChangedAt is the review's as the admin opened it: a decision after the member changed their date is refused (PR 516 review).</summary>
/// <remarks>"verified" (the date on file matches the ID) or "notVerified", with a reason (audited, never shown publicly).</remarks>
public sealed record DobReviewDecision(string? Outcome, string? Reason, DateTimeOffset? ChangedAt = null);
/// <summary>Q125 A (D317): an ID-verified member's registered name change waiting for staff. The current confirmed name is
/// shown; the verified identity record is opened separately through restricted, logged access.</summary>
public sealed record NameReviewView(Guid Id, Guid AccountId, string? DisplayName, string? FirstName, string? LastName, bool Mononym, long Revision,
    DateTimeOffset CreatedAt, DateTimeOffset? ResolvedAt, string? Outcome, string? ResolutionNote = null, string? ResolvedByName = null,
    string? Reason = null);
/// <summary>"matches" (keep ID Verified) or "mismatch" (remove it; the member can verify again), with a reason.</summary>
public sealed record NameReviewDecision(string? Outcome, string? Reason);
/// <summary>Issue 689: a member whose approved ID has a different name and who hasn't yet taken it or asked for a review (D429).
/// Staff can't decide anything until they do; listed so the Name changes page says who is waiting on the member.</summary>
public sealed record NameCorrectionWaitingView(Guid AccountId, string? DisplayName, DateTimeOffset? Since);
/// <summary>
/// D349, #281: the scheduled Home City check as staff see it on the Account overview: "Don't suggest before", the current
/// period (Home City time zone) and the latest count-only result. Never positions, places, trip destinations or days.
/// </summary>
public sealed record HomeCityCheckAdminView(DateOnly? DontSuggestBefore, DateOnly? PeriodFrom, DateOnly? PeriodTo, HomeCityCheckResultView? Latest);
/// <summary>Result: skipped, noSuggestion, suggested or suppressed (dontSuggestBefore, openItem, cooldown, homeCityChanged). Item: none, pending, created or failed.</summary>
public sealed record HomeCityCheckResultView(DateOnly PeriodStart, DateOnly PeriodEnd, string Result, string? Suppression, int LocatedDays, int AwayDays,
    int ExcludedDays, int PartsCovered, string Observed, string Item, string? ItemReference, long? TicketId);
/// <summary>D349: `PUT /api/admin/accounts/{id}/home-city-check`; null clears the date. The reason (up to 300 characters) is audited.</summary>
public sealed record HomeCityCheckChange(DateOnly? DontSuggestBefore, string? Reason = null);
