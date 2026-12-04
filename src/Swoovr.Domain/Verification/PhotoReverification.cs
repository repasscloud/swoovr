namespace Swoovr.Domain;

/// <summary>D546 (issue 836): where a staff request to verify photos again stands.</summary>
public enum ReverificationState { Open, Reverified, Lapsed, Withdrawn, Ended }

/// <summary>D546: what the member's appeal of a reverification request came to.</summary>
public enum ReverificationAppeal { Pending, Upheld, Overturned }

/// <summary>
/// D546 (issue 836, CONFIRMED owner 4 December 2026): staff ask a member with a current Photo Verified badge to verify their
/// photos again, because of a risk signal (a photo or impersonation report) or their own judgement, never on a fixed cadence.
/// The member gets a private notice and a grace period, reverifies with the existing Photo Verified flow (D424) or appeals
/// once. When the grace period ends with neither, the badge ends; nothing else changes and nobody else is told.
/// No new biometric processing: the existing staff comparison of one photo with the public profile photos is reused.
/// </summary>
public sealed class PhotoReverificationRequest
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    /// <summary>One of <see cref="PhotoReverificationPolicy.Reasons"/>; staff-chosen, never free text.</summary>
    public string ReasonCode { get; set; } = "";
    /// <summary>The case it was raised from (a photo or impersonation report), if any.</summary>
    public Guid? CaseId { get; set; }
    public Guid RequestedBy { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public ReverificationState State { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public Guid? ClosedBy { get; set; }
    public string? AppealText { get; set; }
    public DateTimeOffset? AppealedAt { get; set; }
    public ReverificationAppeal? AppealStatus { get; set; }
    public Guid? AppealDecidedBy { get; set; }
    public DateTimeOffset? AppealDecidedAt { get; set; }
}

/// <summary>D546 (issue 836): a staff flag that sends a published profile photo to the photo review queue.</summary>
public sealed class MediaReviewFlag
{
    public Guid Id { get; set; }
    public Guid MediaId { get; set; }
    public Guid AccountId { get; set; }
    /// <summary>"outdated" or "misleading" (<see cref="PhotoReverificationPolicy.FlagReasons"/>).</summary>
    public string Reason { get; set; } = "";
    public Guid? CaseId { get; set; }
    public Guid FlaggedBy { get; set; }
    public DateTimeOffset FlaggedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public Guid? ResolvedBy { get; set; }
    /// <summary>"kept", "removed", "escalated" or "closed" (the photo left the profile some other way).</summary>
    public string? Outcome { get; set; }
}

public static class PhotoReverificationPolicy
{
    /// <summary>D546 DEFAULT: the member has 14 days to verify again or appeal.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromDays(14);
    /// <summary>D546 DEFAULT: an upheld appeal leaves at least 7 more days from the decision.</summary>
    public static readonly TimeSpan AfterUpheldAppeal = TimeSpan.FromDays(7);
    /// <summary>D546 DEFAULT: closed requests and resolved flags are deleted 24 months after they closed.</summary>
    public static readonly TimeSpan ClosedRetention = TimeSpan.FromDays(730);
    public const int AppealMax = 2000;

    /// <summary>Staff reasons (labels: Swoovr.Contracts.PhotoReverificationLabels), each with member wording that never sounds
    /// like an accusation.</summary>
    public static readonly IReadOnlyDictionary<string, string> Reasons = new Dictionary<string, string>
    {
        ["photo-report"] = "We'd like to check your profile photos are still of you.",
        ["impersonation-report"] = "We'd like to check your profile photos are still of you.",
        ["photos-may-be-outdated"] = "We'd like to check your profile photos still show you.",
        ["other"] = "We'd like to check your profile photos are still of you.",
    };

    /// <summary>Why staff send a published photo to review: both are the "Be yourself" guideline (misleading profile imagery).</summary>
    public static readonly IReadOnlyList<string> FlagReasons = ["outdated", "misleading"];

    public static bool Open(PhotoReverificationRequest request) => request.State == ReverificationState.Open;

    /// <summary>
    /// The grace period ran out: due, not reverified, no appeal waiting and no Photo Verified photo waiting for a person (a
    /// photo sent in time is decided first).
    /// </summary>
    public static bool Lapses(PhotoReverificationRequest request, bool photoWaiting, DateTimeOffset now) =>
        Open(request) && request.DueAt <= now && request.AppealStatus != ReverificationAppeal.Pending && !photoWaiting;

    public static bool CanAppeal(PhotoReverificationRequest request) => Open(request) && request.AppealedAt is null;

    /// <summary>
    /// D546 DEFAULT: the band other members see for how long ago Photo Verified was awarded, counted in whole UTC days
    /// from the award (never the date, and never when a photo was taken). Under 30 days, 30 to 90, 91 to 181, then 182 on.
    /// </summary>
    public static string Band(DateTimeOffset verifiedAt, DateTimeOffset now)
    {
        var days = DateOnly.FromDateTime(now.UtcDateTime).DayNumber - DateOnly.FromDateTime(verifiedAt.UtcDateTime).DayNumber;
        return days switch { < 30 => "under-1-month", < 91 => "1-3-months", < 182 => "3-6-months", _ => "6-12-months" };
    }

    public static readonly IReadOnlyList<string> Bands = ["under-1-month", "1-3-months", "3-6-months", "6-12-months"];
}
