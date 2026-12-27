namespace Swoovr.Domain;

public enum ReportPriority { Normal, High, Urgent }

/// <summary>
/// A report category (D131): centrally managed data with a priority; threats and suspected underage are urgent.
/// Labels, order, availability and priority are configuration, not code.
/// </summary>
public sealed class ReportCategory
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public ReportPriority Priority { get; set; }
    public int SortOrder { get; set; }
    public bool Available { get; set; } = true;
    /// <summary>
    /// A Serious Safety Incident category (policy §9, owner Q77, D190): offered only in the separate serious-incident
    /// pathway, always urgent, always the admin queue, escalated and preserved under a provisional legal hold.
    /// </summary>
    public bool Serious { get; set; }
}

/// <summary>
/// What a report is about (D131). Stored by name, so types that arrive later (conversations, messages, photos,
/// albums) need no redesign; <see cref="ReportPolicy.Supported"/> says which can be reported today.
/// </summary>
public enum ReportSubject { Profile, Request, Conversation, Message, Photo, Album, Bot, Voice, SocialLink }

/// <summary>
/// One member's report. The subject account is the person (or bot) reported; SubjectRef is the reported object's id
/// (a profile's public id, a request id). Text is the reporter's optional note (up to 2,000 characters); it is case
/// evidence, never written to the audit log.
/// </summary>
public sealed class Report
{
    public Guid Id { get; set; }
    public Guid ReporterAccountId { get; set; }
    /// <summary>Reporter-owned optional meeting context, never shared with the reported person.</summary>
    public Guid? MeetingSafetySessionId { get; set; }
    public Guid SubjectAccountId { get; set; }
    public ReportSubject SubjectType { get; set; }
    public string SubjectRef { get; set; } = "";
    public string CategoryId { get; set; } = "";
    public ReportPriority Priority { get; set; }
    public string? Text { get; set; }
    public Guid CaseId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Serious incidents (D190): whether the reporter has contacted or wants to contact police; never acted on by Swoovr.</summary>
    public string? Police { get; set; }
    /// <summary>The police reference the reporter gave, sealed with the evidence key (D190); never in clear, never in the audit log.</summary>
    public byte[]? PoliceReference { get; set; }
    /// <summary>#50: the member-facing reference (SW-XXXXXX) support looks up; given to older reports when first shown.</summary>
    public string? SupportReference { get; set; }
}

public enum CaseStatus { Open, UnderReview, Reviewed, Closed }
public enum CaseQueue { Support, Admin }

/// <summary>
/// A moderation case (D131, D133): every open report about the same account joins one case (duplicates consolidated).
/// Reports about staff-affiliated accounts go to the admin queue (D134). An urgent case is escalated at once and stays
/// open until someone acknowledges it (D135).
/// </summary>
public sealed class ModerationCase
{
    public Guid Id { get; set; }
    public Guid SubjectAccountId { get; set; }
    public CaseStatus Status { get; set; }
    public CaseQueue Queue { get; set; }
    public ReportPriority Priority { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? EscalatedAt { get; set; }
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public Guid? AcknowledgedBy { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public Guid? ClosedBy { get; set; }
    /// <summary>D216: qualifying review content was disposed after its schedule; minimal compliance records remain separately.</summary>
    public DateTimeOffset? EvidencePurgedAt { get; set; }
    /// <summary>A case Swoovr opened itself, without a report: "returning-terminated" (D171). Null for reported cases.</summary>
    public string? SystemFlag { get; set; }
    /// <summary>
    /// D465 (#373): returning-member matches seen on this case: "identity" (verified name and date of birth), "phone" or
    /// "email" against a terminated member. A lead for staff, never proof and never a block. A match on a member who
    /// already has an open case is added here (one open case per member), so it's never lost.
    /// </summary>
    public List<string> MatchSignals { get; set; } = [];
    /// <summary>Q207 (D522): the reviewer who owns the case, by claim; released by them or an admin.</summary>
    public Guid? AssignedTo { get; set; }
    public DateTimeOffset? AssignedAt { get; set; }
}

public enum CaseSignOffState { Proposed, Approved, Rejected }

/// <summary>
/// Q207 (D522, #743): on a case about a staff member, a decision is proposed and takes effect only once a different admin
/// with no conflict and the Trust and Safety Leader have approved it, neither of them the proposer. The request is kept
/// as proposed (its member-facing reason and internal note included) so the approvers sign off exactly what runs.
/// </summary>
public sealed class CaseSignOff
{
    public Guid Id { get; set; }
    public Guid CaseId { get; set; }
    public Guid SubjectAccountId { get; set; }
    /// <summary>dismiss, warn, restrict, suspend or terminate.</summary>
    public string Action { get; set; } = "";
    /// <summary>The ModerationActionRequest as proposed (JSON).</summary>
    public string Request { get; set; } = "";
    public Guid ProposedBy { get; set; }
    public DateTimeOffset ProposedAt { get; set; }
    public Guid? AdminApprovedBy { get; set; }
    public DateTimeOffset? AdminApprovedAt { get; set; }
    public Guid? LeaderApprovedBy { get; set; }
    public DateTimeOffset? LeaderApprovedAt { get; set; }
    public Guid? RejectedBy { get; set; }
    public CaseSignOffState State { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
}

public enum SignOffRefusal { None, NotPending, OwnProposal, AlreadyApproved, NotEligible }

/// <summary>Q207 (D522): who may approve which part of a sign-off.</summary>
public static class CaseSignOffPolicy
{
    /// <summary>A case about a staff member: the subject is marked as staff (D134) or is a staff member's linked member
    /// account. The Admin queue alone isn't enough: serious incidents and returning-member matches are there too.</summary>
    public static bool Required(bool subjectIsStaff) => subjectIsStaff;

    /// <summary>
    /// The approval this approver gives: the leader's part if they hold the leader role and it is open, else the admin part
    /// if they are an admin and it is open. Never the proposer, never twice by one person, except that the leader also gives
    /// the admin part when no other eligible admin exists (DEFAULT, D522).
    /// </summary>
    public static (SignOffRefusal Refusal, bool Admin, bool Leader) Approve(CaseSignOff signOff, Guid approver, bool isAdmin, bool isLeader, bool noOtherAdmin)
    {
        if (signOff.State != CaseSignOffState.Proposed) return (SignOffRefusal.NotPending, false, false);
        if (signOff.ProposedBy == approver) return (SignOffRefusal.OwnProposal, false, false);
        var leader = isLeader && signOff.LeaderApprovedBy is null;
        var admin = isAdmin && signOff.AdminApprovedBy is null && (!leader || noOtherAdmin) && signOff.LeaderApprovedBy != approver;
        if (leader && signOff.AdminApprovedBy == approver) leader = false;
        if (!leader && !admin)
            return (signOff.AdminApprovedBy == approver || signOff.LeaderApprovedBy == approver ? SignOffRefusal.AlreadyApproved : SignOffRefusal.NotEligible, false, false);
        return (SignOffRefusal.None, admin, leader);
    }

    /// <summary>Q218.1 A (owner, 6 December 2026): during the beta the Trust and Safety Leader is held by the owner and one
    /// named deputy admin, so at most two accounts hold it. Either leader gives the leader approval when the other proposed
    /// or is conflicted.</summary>
    public const int MaxLeaders = 2;

    /// <summary>Q218.1 A: whether another account may be made leader, given how many other accounts hold it now.</summary>
    public static bool CanAppointLeader(int othersHolding) => othersHolding < MaxLeaders;

    public static bool Complete(CaseSignOff signOff) => signOff.AdminApprovedBy is not null && signOff.LeaderApprovedBy is not null;

    /// <summary>Rejecting needs the same standing as approving: an admin or the leader, never the proposer.</summary>
    public static SignOffRefusal Reject(CaseSignOff signOff, Guid rejector, bool isAdmin, bool isLeader) =>
        signOff.State != CaseSignOffState.Proposed ? SignOffRefusal.NotPending
        : signOff.ProposedBy == rejector ? SignOffRefusal.OwnProposal
        : isAdmin || isLeader ? SignOffRefusal.None : SignOffRefusal.NotEligible;
}

/// <summary>
/// What the reported thing looked like when it was reported (D131: evidence preserved), as a small JSON snapshot. Read
/// only by staff working the case; never in the audit log, never shown to the reporter.
/// </summary>
public sealed class CaseEvidence
{
    public Guid Id { get; set; }
    public Guid CaseId { get; set; }
    public Guid ReportId { get; set; }
    public string Kind { get; set; } = "";
    /// <summary>Plain snapshot: legacy rows from before Q206 (D521), and content-removal markers (ids only). A report's own
    /// snapshots are sealed into evidence_items instead and this is null.</summary>
    public string? Snapshot { get; set; }
    /// <summary>Q206 (D521): the sealed copy in evidence_items (no hold; its case and report set), and its SHA-256.</summary>
    public Guid? EvidenceItemId { get; set; }
    public byte[]? Sha256 { get; set; }
    /// <summary>Objects referenced by this independent review snapshot. Null denotes legacy provenance; disposal checks its snapshot conservatively.</summary>
    public Guid[]? MediaIds { get; set; }
    public DateTimeOffset CapturedAt { get; set; }
}

public enum SanctionKind { Warning, Restriction, Suspension, Termination }

/// <summary>
/// A moderation action on an account (D133). Restrictions last up to 30 days and are targeted (out of discovery, no new
/// requests, no messages); suspensions up to 90 days (no normal member functions); termination is permanent; a warning
/// is a notice only. Every action has a reason, actor, time and audit entry; expired sanctions lift by themselves.
/// </summary>
public sealed class Sanction
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public Guid? CaseId { get; set; }
    public SanctionKind Kind { get; set; }
    public bool HideFromDiscovery { get; set; }
    public bool NoNewRequests { get; set; }
    public bool NoMessages { get; set; }
    /// <summary>Q132 B (D325): no new profile or chat photos while the restriction lasts.</summary>
    public bool NoPhotoUploads { get; set; }
    /// <summary>A staff-written reason, shown in the admin app and in the member's notice; never in the audit log.</summary>
    public string Reason { get; set; } = "";
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public Guid CreatedBy { get; set; }
    /// <summary>The role the actor used; support can't lift what an admin applied.</summary>
    public AccountRole CreatedByRole { get; set; }
    public DateTimeOffset? LiftedAt { get; set; }
    public Guid? LiftedBy { get; set; }
    /// <summary>D323: the set reason chosen by staff (stable wire code); <see cref="Reason"/> stays the member-facing message.</summary>
    public string? ReasonCode { get; set; }
    /// <summary>D323: an optional internal note, never shown to the member and never in the audit log.</summary>
    public string? InternalNote { get; set; }
}

public enum AppealStatus { Pending, Upheld, Overturned }

/// <summary>One appeal per action within 30 days (D135), decided by someone other than the original decider.</summary>
public sealed class Appeal
{
    public Guid Id { get; set; }
    public Guid SanctionId { get; set; }
    public Guid AccountId { get; set; }
    public string? Text { get; set; }
    public AppealStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
}

public enum NoticeKind { Warning, Restriction, Suspension, Termination, AppealUpheld, AppealOverturned, SanctionLifted, ContentRemoved }

/// <summary>An in-app notice to a member about an action on their account (D135); optionally also emailed.</summary>
public sealed class MemberNotice
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public NoticeKind Kind { get; set; }
    public Guid? SanctionId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}

/// <summary>
/// The admin-set link from a staff-realm account to the one member account its owner uses personally (D134, D146), so no
/// admin decides a case about their own member account.
/// </summary>
public sealed class StaffMemberLink
{
    public Guid StaffAccountId { get; set; }
    public Guid MemberAccountId { get; set; }
    public DateTimeOffset LinkedAt { get; set; }
    public Guid LinkedBy { get; set; }
}

public enum ModerationAction { Dismiss, Warn, Restrict, Suspend, Terminate, Lift, RevokeStaffAffiliation, Acknowledge, DecideAppeal }

public enum ModerationRefusal { None, NotPermitted, StaffAffiliatedCase, OwnAccount, AdminSanction, TooLong, ReasonRequired }

/// <summary>
/// Who may do what in moderation (D133–D135, roles D322). Support reviews, dismisses, warns and restricts for up to 30 days;
/// Trust & Safety does everything Support does and enforces independently for up to 90 days (restrict or suspend); only
/// admins terminate, revoke staff affiliation, decide appeals and work staff-affiliated cases. Legal takes no member
/// sanctions here (its legal access blocks use the sign-in lock). Nobody decides about their own member account, and
/// nobody lifts an action taken by a higher role. Facts come from application records only.
/// </summary>
public static class ModerationPolicy
{
    public static readonly TimeSpan MaxRestriction = TimeSpan.FromDays(30);
    public static readonly TimeSpan MaxSuspension = TimeSpan.FromDays(90);
    public const int ReasonMax = 1000;

    /// <summary>Rank for "can't override a higher role": Support 1, Trust & Safety 2, Admin 3.</summary>
    public static int Rank(AccountRole role) => role switch { AccountRole.Admin => 3, AccountRole.TrustSafety => 2, AccountRole.Support => 1, _ => 0 };

    /// <summary>The longest restriction this role may set: 30 days for Support, 90 for Trust & Safety and Admin.</summary>
    public static TimeSpan MaxRestrictionFor(AccountRole role) => role is AccountRole.Admin or AccountRole.TrustSafety ? MaxSuspension : MaxRestriction;

    /// <summary>Which of warn, restrict, suspend and terminate this role may apply.</summary>
    public static bool MayApply(AccountRole role, SanctionKind kind) => kind switch
    {
        SanctionKind.Warning or SanctionKind.Restriction => Rank(role) >= 1,
        SanctionKind.Suspension => Rank(role) >= 2,
        SanctionKind.Termination => role == AccountRole.Admin,
        _ => false,
    };

    public static ModerationRefusal Check(ModerationAction action, AccountRole actor, bool staffAffiliatedSubject, bool ownAccount,
        TimeSpan? duration = null, string? reason = null, Sanction? lifting = null)
    {
        if (Rank(actor) == 0) return ModerationRefusal.NotPermitted;
        if (ownAccount) return ModerationRefusal.OwnAccount;
        if (staffAffiliatedSubject && actor != AccountRole.Admin) return ModerationRefusal.StaffAffiliatedCase;
        if (action == ModerationAction.Suspend && !MayApply(actor, SanctionKind.Suspension)) return ModerationRefusal.NotPermitted;
        if (action is ModerationAction.Terminate or ModerationAction.RevokeStaffAffiliation && actor != AccountRole.Admin) return ModerationRefusal.NotPermitted;
        if (action == ModerationAction.Lift && lifting is not null)
        {
            if (Rank(lifting.CreatedByRole) > Rank(actor)) return ModerationRefusal.AdminSanction;
            if (lifting.Kind == SanctionKind.Termination && actor != AccountRole.Admin) return ModerationRefusal.NotPermitted;
            if (lifting.Kind == SanctionKind.Suspension && !MayApply(actor, SanctionKind.Suspension)) return ModerationRefusal.NotPermitted;
        }
        if (action is ModerationAction.Warn or ModerationAction.Restrict or ModerationAction.Suspend or ModerationAction.Terminate or ModerationAction.Lift
            && string.IsNullOrWhiteSpace(reason)) return ModerationRefusal.ReasonRequired;
        if (reason is { Length: > ReasonMax }) return ModerationRefusal.ReasonRequired;
        if (action == ModerationAction.Restrict && (duration is null || duration <= TimeSpan.Zero || duration > MaxRestrictionFor(actor))) return ModerationRefusal.TooLong;
        if (action == ModerationAction.Suspend && (duration is null || duration <= TimeSpan.Zero || duration > MaxSuspension)) return ModerationRefusal.TooLong;
        return ModerationRefusal.None;
    }

    /// <summary>
    /// Appeals (D135): one per action (warnings included), within 30 days of it, by the sanctioned member; decided by an
    /// admin (D322) other than the original decider.
    /// </summary>
    public static readonly TimeSpan AppealWindow = TimeSpan.FromDays(30);

    public static bool MayAppeal(Sanction sanction, Guid member, bool alreadyAppealed, DateTimeOffset now) =>
        sanction.AccountId == member && !alreadyAppealed && sanction.LiftedAt is null && now - sanction.StartsAt <= AppealWindow;

    public static ModerationRefusal MayDecideAppeal(Sanction sanction, Guid decider, AccountRole role, bool staffAffiliatedSubject, bool ownAccount)
    {
        // D322: appeals are an Admin decision.
        if (role != AccountRole.Admin) return ModerationRefusal.NotPermitted;
        if (ownAccount) return ModerationRefusal.OwnAccount;
        if (sanction.CreatedBy == decider) return ModerationRefusal.NotPermitted; // someone other than the original decider
        if (staffAffiliatedSubject && role != AccountRole.Admin) return ModerationRefusal.StaffAffiliatedCase;
        if (sanction.CreatedByRole == AccountRole.Admin && role != AccountRole.Admin) return ModerationRefusal.AdminSanction;
        return ModerationRefusal.None;
    }
}

/// <summary>What the account's live sanctions mean right now (D133); expired or lifted ones count for nothing.</summary>
/// <remarks>
/// Owner answer to Q132 B (D325, supersedes D160): a restriction limits only what it names (out of discovery, no new
/// requests, no messages, no photo uploads) and the member keeps using everything else; a restriction that names nothing
/// limits all four. Suspension and termination still bar the member: only their account, notices and appeals stay open.
/// </remarks>
public sealed record Enforcement(bool Suspended, bool Terminated, bool HiddenFromDiscovery, bool NoNewRequests, bool NoMessages, bool Restricted = false,
    bool NoPhotoUploads = false, DateTimeOffset? RestrictedUntil = null)
{
    public static readonly Enforcement None = new(false, false, false, false, false);
    /// <summary>Suspended or terminated: no normal member functions (D325).</summary>
    public bool Barred => Suspended || Terminated;
    /// <summary>The account state members and the web host see: active, restricted, suspended or terminated.</summary>
    public string State => Terminated ? "terminated" : Suspended ? "suspended" : Restricted ? "restricted" : "active";
    /// <summary>Wire codes of what a live restriction limits, for the member's notice (D325).</summary>
    public IReadOnlyList<string> Limits => Barred || !Restricted ? [] :
        new[] { HiddenFromDiscovery ? "discovery" : null, NoNewRequests ? "requests" : null, NoMessages ? "messages" : null, NoPhotoUploads ? "photos" : null }
            .OfType<string>().ToList();

    public static bool Live(Sanction s, DateTimeOffset now) => s.LiftedAt is null && s.StartsAt <= now && (s.EndsAt is null || s.EndsAt > now);

    /// <summary>D325: what one restriction limits; naming nothing means all four.</summary>
    public static (bool Discovery, bool Requests, bool Messages, bool Photos) Scope(Sanction s) =>
        s.HideFromDiscovery || s.NoNewRequests || s.NoMessages || s.NoPhotoUploads
            ? (s.HideFromDiscovery, s.NoNewRequests, s.NoMessages, s.NoPhotoUploads) : (true, true, true, true);

    public static Enforcement For(IEnumerable<Sanction> sanctions, DateTimeOffset now)
    {
        var live = sanctions.Where(s => Live(s, now)).ToList();
        var terminated = live.Any(s => s.Kind == SanctionKind.Termination);
        var suspended = live.Any(s => s.Kind == SanctionKind.Suspension);
        var restrictions = live.Where(s => s.Kind == SanctionKind.Restriction).Select(s => (Sanction: s, Scope: Scope(s))).ToList();
        var barred = terminated || suspended;
        return new(suspended, terminated, barred || restrictions.Any(r => r.Scope.Discovery), barred || restrictions.Any(r => r.Scope.Requests),
            barred || restrictions.Any(r => r.Scope.Messages), restrictions.Count > 0, barred || restrictions.Any(r => r.Scope.Photos),
            restrictions.Count > 0 ? restrictions.Max(r => r.Sanction.EndsAt) : null);
    }
}

/// <summary>Reporting rules (D131).</summary>
public static class ReportPolicy
{
    public const int TextMax = 2000;
    /// <summary>DEFAULT abuse limit (no fixed daily cap, D131): non-urgent reports per reporter per 10 minutes; urgent always accepted.</summary>
    public const int BurstLimit = 10;
    public static readonly TimeSpan BurstWindow = TimeSpan.FromMinutes(10);

    /// <summary>Subjects that exist in the product today. Issue 467: a photo on another member's profile; albums come later.</summary>
    public static bool Supported(ReportSubject subject) => subject is ReportSubject.Profile or ReportSubject.Request or ReportSubject.Bot or ReportSubject.Conversation or ReportSubject.Message or ReportSubject.Photo or ReportSubject.Voice or ReportSubject.SocialLink;

    /// <summary>
    /// What the reporter sees (D131): Submitted, Under review, Reviewed or Closed. Since D190 a closed report also shows a
    /// general outcome (<see cref="Outcome"/>), never the specific action.
    /// </summary>
    public static string ReporterStatus(CaseStatus status) => status switch
    {
        CaseStatus.Open => "submitted",
        CaseStatus.UnderReview => "underReview",
        CaseStatus.Reviewed => "reviewed",
        _ => "closed",
    };

    /// <summary>
    /// D190 (policy §9, supersedes D131's "never the outcome"): once the case is closed, "actionTaken" when any action was
    /// taken on the case after the report, otherwise "noBreachFound"; nothing while it is open. Never which action.
    /// </summary>
    public static string? Outcome(CaseStatus status, bool actionAfterReport) =>
        status != CaseStatus.Closed ? null : actionAfterReport ? "actionTaken" : "noBreachFound";

    /// <summary>D190: what the reporter says about police; null when they didn't say.</summary>
    public static readonly IReadOnlyList<string> PoliceAnswers = ["contacted", "will-contact", "not-now"];
    public const int PoliceReferenceMax = 100;
    /// <summary>D190: messages a reporter may pick from the conversation as evidence.</summary>
    public const int ChosenMessagesMax = 20;

    /// <summary>The queue for a case (D134, D190): staff-affiliated subjects and serious incidents go to admins.</summary>
    public static CaseQueue QueueFor(bool staffAffiliatedSubject, bool serious) => staffAffiliatedSubject || serious ? CaseQueue.Admin : CaseQueue.Support;

    public static bool RateLimited(ReportPriority priority, int recentNonUrgent) => priority != ReportPriority.Urgent && recentNonUrgent >= BurstLimit;

    /// <summary>The queue for a case (D134): staff-affiliated subjects go to admins.</summary>
    public static CaseQueue QueueFor(bool staffAffiliatedSubject) => staffAffiliatedSubject ? CaseQueue.Admin : CaseQueue.Support;

    public static ReportPriority Max(ReportPriority a, ReportPriority b) => a > b ? a : b;

    /// <summary>
    /// Issue 840 (D537, DEFAULT): the dedicated impersonation reasons, appended as data with stable ids: someone pretending to be
    /// the reporter, using the reporter's photos, or pretending to be someone else (a public figure included). On these the
    /// reporter may point to photos on the reported profile that aren't the reported member's (<see cref="ClaimedPhotosMax"/>).
    /// </summary>
    public static readonly IReadOnlyList<string> PhotoClaimCategories = ["impersonating-me", "my-photos", "impersonating-other"];

    /// <summary>D537: the reasons staff find under the queue's Impersonation filter: the dedicated ones and the older "fake".</summary>
    public static readonly IReadOnlyList<string> ImpersonationCategories = [.. PhotoClaimCategories, "fake"];

    /// <summary>D537: photos a reporter may point to in one report (a profile's main and mode photos together stay under this).</summary>
    public const int ClaimedPhotosMax = 20;

    public static bool Impersonation(string? category) => category is not null && ImpersonationCategories.Contains(category);

    /// <summary>
    /// D537: whether a report may point to photos: only on a dedicated impersonation reason, at most <see cref="ClaimedPhotosMax"/>,
    /// no repeats. None at all is always fine (the photos are optional). Which photos are the subject's is the API's check.
    /// </summary>
    public static bool ClaimedPhotosAllowed(string category, IReadOnlyCollection<Guid>? photos) =>
        photos is not { Count: > 0 } || PhotoClaimCategories.Contains(category) && photos.Count <= ClaimedPhotosMax && photos.Distinct().Count() == photos.Count && !photos.Contains(Guid.Empty);
}

public enum PlanTier { Free, Plus, Premium }
public enum EntitlementSource { AdminGrant, Promotion, Founding, Paid }

/// <summary>
/// A tier a member holds for a period (D151): admin grants for the beta, later promotions and paid plans. Complimentary
/// grants are never charged; a lapsed or revoked one falls back to Free. Founding membership stays separate (D63) and is
/// read from the profile.
/// </summary>
public sealed class Entitlement
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public PlanTier Tier { get; set; }
    public EntitlementSource Source { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public string Reason { get; set; } = "";
    public Guid? GrantedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? RevokedBy { get; set; }
    /// <summary>D323: optional internal note on a grant; <see cref="Reason"/> holds the set reason code for new grants.</summary>
    public string? Note { get; set; }
    /// <summary>D323: the set reason code recorded when a grant is revoked.</summary>
    public string? RevokedReason { get; set; }
    /// <summary>D571: the paid subscription this plan comes from; one row each. Only BillingSync writes it.</summary>
    public Guid? BillingSubscriptionId { get; set; }
}

/// <summary>
/// The one place that decides a member's effective tier (D137, D151): the highest valid entitlement among grants,
/// promotions, founding membership and paid plans. Features ask this, never Stripe. DEFAULT: founding membership gives
/// Plus for its free period (FoundingPlus, D562).
/// </summary>
public static class EntitlementPolicy
{
    public static bool Valid(Entitlement e, DateTimeOffset now) => e.RevokedAt is null && e.StartsAt <= now && (e.EndsAt is null || e.EndsAt > now);

    public static PlanTier Effective(IEnumerable<Entitlement> entitlements, bool foundingPlus, DateTimeOffset now)
    {
        var tier = entitlements.Where(e => Valid(e, now)).Select(e => e.Tier).DefaultIfEmpty(PlanTier.Free).Max();
        if (foundingPlus && tier < PlanTier.Plus) tier = PlanTier.Plus;
        return tier;
    }

    public const int ReasonMax = 500;
    /// <summary>DEFAULT: an admin grant runs at most a year at a time (extend to continue).</summary>
    public static readonly TimeSpan MaxGrant = TimeSpan.FromDays(366);

    public static bool ValidGrant(PlanTier tier, DateTimeOffset starts, DateTimeOffset? ends, string? reason) =>
        tier != PlanTier.Free && ends is { } end && end > starts && end - starts <= MaxGrant
        && !string.IsNullOrWhiteSpace(reason) && reason.Length <= ReasonMax;
}
