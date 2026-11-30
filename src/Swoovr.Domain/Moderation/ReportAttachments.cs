namespace Swoovr.Domain;

/// <summary>
/// D499 (#86, amends D190(4) and D193): images a reporter attaches to a report, ordinary or serious. Each is uploaded first
/// (one per request) as a private <see cref="MediaItem"/> with <see cref="Purpose"/>, through the same malware check,
/// quarantine and screening as every upload, and only then named in the report (up to <see cref="MaxPerReport"/>). It is
/// never shown to the reported member, to any other member, or back to the reporter (they keep only their own preview and
/// a state): staff see it on the case under the restricted case-view rules (D197). A blocked one follows the known-content
/// route (sealed, a Serious Safety Incident, no staff view or download). Serious reports and held accounts seal it into
/// the evidence store with the rest of the case (D189, D192).
/// </summary>
public static class ReportEvidencePolicy
{
    public const string Purpose = "report-evidence";
    /// <summary>CONFIRMED (D499): images one report may carry.</summary>
    public const int MaxPerReport = 3;
    /// <summary>DEFAULT (D499): report images a member may upload in a day, so the upload can't be used as free storage.</summary>
    public const int PerDay = 10;
    public static readonly TimeSpan Day = TimeSpan.FromDays(1);
    /// <summary>DEFAULT (D499): an upload must be named in a report within this window; unused ones are purged after it.</summary>
    public static readonly TimeSpan LinkWindow = TimeSpan.FromHours(24);
    /// <summary>
    /// DEFAULT (D499): an unused upload is purged by the first media sweep after this, one hour past <see cref="LinkWindow"/>,
    /// so a report being sent at the very end of the window never races the purge.
    /// </summary>
    public static readonly TimeSpan PurgeAfter = LinkWindow + TimeSpan.FromHours(1);

    /// <summary>
    /// What the reporter is told about their image: "checking" while screening runs, "ready" once it may go with the report
    /// (passed, or flagged for staff to look at with care), "unusable" otherwise. A blocked image reads exactly like any
    /// other refusal (procedure §4: never tip anyone off).
    /// </summary>
    public static string ReporterState(MediaItem item) => item switch
    {
        { RemovedAt: not null } => "unusable",
        { Status: MediaStatus.Pending } => "checking",
        { Status: MediaStatus.Passed or MediaStatus.Uncertain } => "ready",
        _ => "unusable",
    };

    /// <summary>
    /// What staff see on the case: "checking", "ready" (passed), "flagged" (screening flagged it; opens like other case
    /// photos, with care), "withheld" (blocked: no image, no download), "retained" (screened, then marked removed, for example
    /// when the reporter deleted their account, but its image is still kept as case evidence: it opens like the others) or
    /// "removed" (gone under retention, or never screened).
    /// </summary>
    public static string StaffState(MediaItem? item) => item switch
    {
        null => "removed",
        { Status: MediaStatus.Blocked } => "withheld",
        { Status: MediaStatus.Pending, RemovedAt: null } => "checking",
        { Status: MediaStatus.Passed, RemovedAt: null, ObjectKey: not null } => "ready",
        { Status: MediaStatus.Uncertain, RemovedAt: null, ObjectKey: not null } => "flagged",
        // PR 757 review: the same rule as the case view itself (MediaPolicy.CaseReviewable): screened and its image still kept.
        { ObjectKey: not null } when Openable(item) => "retained",
        _ => "removed",
    };

    /// <summary>Whether staff may open it through the case view: screened, not blocked, and its image still kept outside the sealed store.</summary>
    public static bool Openable(MediaItem item) => MediaPolicy.CaseReviewable(item) && item.ObjectKey is { } key && !key.StartsWith("evidence/", StringComparison.Ordinal);

    /// <summary>
    /// Whether this upload may be named in a new report by <paramref name="reporter"/> now: their own report image, kept, uploaded
    /// within <see cref="LinkWindow"/>, and still checking or usable (a refused or blocked one is refused like a missing one).
    /// </summary>
    public static bool Linkable(MediaItem item, Guid reporter, DateTimeOffset now) =>
        item.AccountId == reporter && item.Purpose == Purpose && item.RemovedAt is null && item.ObjectKey is not null
        && item.Status is MediaStatus.Pending or MediaStatus.Passed or MediaStatus.Uncertain
        && now - item.CreatedAt <= LinkWindow && item.CreatedAt <= now + TimeSpan.FromMinutes(5);

    /// <summary>Whether a request's attachment ids are acceptable in shape: at most three, none repeated, no empty id.</summary>
    public static bool ValidShape(IReadOnlyCollection<Guid>? ids) =>
        ids is null || ids.Count <= MaxPerReport && ids.Distinct().Count() == ids.Count && !ids.Contains(Guid.Empty);
}

/// <summary>
/// D499: one image attached to one report, in the order the reporter added it. The media id is the key, so an image can
/// belong to one report only. It goes with its report, and with its media item once retention removes that.
/// </summary>
public sealed class ReportAttachment
{
    public Guid MediaId { get; set; }
    public Guid ReportId { get; set; }
    public int Position { get; set; }
    public DateTimeOffset LinkedAt { get; set; }
}
