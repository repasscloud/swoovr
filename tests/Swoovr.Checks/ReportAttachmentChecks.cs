using Microsoft.Extensions.Configuration;
using Swoovr.Client;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Media;

/// <summary>
/// D499 (#86): images a reporter attaches to a report. The limits (3 per report, 10 a day, 24 hours to use one, purged an
/// hour later), who may attach which upload (D518: a blocked one too; the reporter's other unusable ones are left out), what
/// the reporter and staff read about each image, its private store place, and the words the report forms show.
/// </summary>
static class ReportAttachmentChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Report attachment check failed: " + what); checks++; }
        var now = DateTimeOffset.UtcNow;
        Guid reporter = Guid.NewGuid(), other = Guid.NewGuid();
        MediaItem Upload(Action<MediaItem>? change = null)
        {
            var item = new MediaItem { Id = Guid.NewGuid(), AccountId = reporter, Purpose = ReportEvidencePolicy.Purpose, Status = MediaStatus.Pending, CreatedAt = now.AddHours(-1) };
            item.ObjectKey = MediaKeys.Quarantine(item.Id);
            change?.Invoke(item);
            return item;
        }

        // Q212 (D517, #758): off unless switched on; the contract's flag defaults to off too.
        IConfiguration Config(string? value) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [Swoovr.Api.Moderation.ReportAttachmentEndpoints.Switch] = value }).Build();
        Expect(Swoovr.Api.Moderation.ReportAttachmentEndpoints.Switch == "Reports:Attachments:Enabled", "D517: the switch name");
        Expect(!Swoovr.Api.Moderation.ReportAttachmentEndpoints.Enabled(Config(null)) && !Swoovr.Api.Moderation.ReportAttachmentEndpoints.Enabled(Config("false"))
            && Swoovr.Api.Moderation.ReportAttachmentEndpoints.Enabled(Config("true")), "D517: report images are off unless switched on");
        Expect(!new ReportCategoryView("spam", "Spam").Attachments, "D517: a reason says no images unless the API says otherwise");
        Expect(ReportEvidencePolicy.Purpose == "report-evidence" && ReportEvidencePolicy.MaxPerReport == 3, "D499: the purpose and up to 3 images per report");
        Expect(ReportEvidencePolicy.PerDay == 10 && ReportEvidencePolicy.Day == TimeSpan.FromDays(1), "DEFAULT: 10 report images a day");
        Expect(ReportEvidencePolicy.LinkWindow == TimeSpan.FromHours(24) && ReportEvidencePolicy.PurgeAfter == TimeSpan.FromHours(25), "DEFAULT: used within 24 hours, purged after 25");
        Expect(ReportEvidencePolicy.Purpose != AttachmentPolicy.Purpose && ReportEvidencePolicy.Purpose != PhotoVerificationPolicy.Purpose, "its own purpose, never a chat or verification photo");

        // Which uploads a report may name.
        Expect(ReportEvidencePolicy.Linkable(Upload(), reporter, now), "the reporter's own image, still checking");
        Expect(ReportEvidencePolicy.Linkable(Upload(i => i.Status = MediaStatus.Passed), reporter, now), "a passed one");
        Expect(ReportEvidencePolicy.Linkable(Upload(i => i.Status = MediaStatus.Uncertain), reporter, now), "a flagged one (staff open it with care)");
        Expect(!ReportEvidencePolicy.Linkable(Upload(), other, now), "never someone else's upload");
        Expect(!ReportEvidencePolicy.Linkable(Upload(i => i.Purpose = null), reporter, now), "never a profile photo");
        Expect(!ReportEvidencePolicy.Linkable(Upload(i => i.Purpose = AttachmentPolicy.Purpose), reporter, now), "never a chat photo");
        Expect(!ReportEvidencePolicy.Linkable(Upload(i => i.RemovedAt = now), reporter, now), "never a removed one");
        Expect(!ReportEvidencePolicy.Linkable(Upload(i => i.ObjectKey = null), reporter, now), "never one whose image is gone");
        foreach (var refused in new[] { MediaStatus.Rejected, MediaStatus.Removed })
            Expect(!ReportEvidencePolicy.Linkable(Upload(i => i.Status = refused), reporter, now), $"never a {refused} one (silently left out, D518)");
        // D518 (Q213): a blocked one goes with the report (its case and hold are then about the reported member), with or without
        // an object key, since its bytes are sealed; never someone else's, a removed one or one past the window.
        Expect(ReportEvidencePolicy.Linkable(Upload(i => i.Status = MediaStatus.Blocked), reporter, now)
            && ReportEvidencePolicy.Linkable(Upload(i => (i.Status, i.ObjectKey) = (MediaStatus.Blocked, MediaKeys.Evidence(i.Id))), reporter, now)
            && ReportEvidencePolicy.Linkable(Upload(i => (i.Status, i.ObjectKey) = (MediaStatus.Blocked, null)), reporter, now), "D518: a blocked one, sealed or not");
        Expect(!ReportEvidencePolicy.Linkable(Upload(i => i.Status = MediaStatus.Blocked), other, now)
            && !ReportEvidencePolicy.Linkable(Upload(i => (i.Status, i.RemovedAt) = (MediaStatus.Blocked, now)), reporter, now)
            && !ReportEvidencePolicy.Linkable(Upload(i => (i.Status, i.CreatedAt) = (MediaStatus.Blocked, now.AddHours(-24).AddSeconds(-1))), reporter, now),
            "D518: never someone else's blocked one, a removed one or one past the window");
        // Own: whether naming it fails the whole report (not the reporter's own report image) or only leaves it out.
        Expect(ReportEvidencePolicy.Own(Upload(i => i.Status = MediaStatus.Rejected), reporter) && !ReportEvidencePolicy.Own(Upload(), other)
            && !ReportEvidencePolicy.Own(Upload(i => i.Purpose = null), reporter) && !ReportEvidencePolicy.Own(Upload(i => i.Purpose = AttachmentPolicy.Purpose), reporter),
            "D518: only the reporter's own report images can be named at all");
        // Never linked (DEFAULT): escalated with ids only once no report can name it.
        Expect(!ReportEvidencePolicy.NeverLinked(Upload(i => i.Status = MediaStatus.Blocked), now), "D518: a fresh blocked one waits for its report");
        Expect(!ReportEvidencePolicy.NeverLinked(Upload(i => (i.Status, i.CreatedAt) = (MediaStatus.Blocked, now - ReportEvidencePolicy.PurgeAfter)), now)
            && ReportEvidencePolicy.NeverLinked(Upload(i => (i.Status, i.CreatedAt) = (MediaStatus.Blocked, now - ReportEvidencePolicy.PurgeAfter - TimeSpan.FromSeconds(1))), now),
            "D518: never linked once the window and its purge margin have passed");
        Expect(ReportEvidencePolicy.NeverLinked(Upload(i => (i.Status, i.RemovedAt) = (MediaStatus.Blocked, now)), now), "D518: or at once when the reporter removed it");
        Expect(!ReportEvidencePolicy.NeverLinked(Upload(i => (i.Status, i.CreatedAt) = (MediaStatus.Passed, now.AddDays(-3))), now)
            && !ReportEvidencePolicy.NeverLinked(Upload(i => (i.Status, i.Purpose, i.RemovedAt) = (MediaStatus.Blocked, null, now)), now), "D518: only blocked report images");
        Expect(ReportEvidencePolicy.Linkable(Upload(i => i.CreatedAt = now.AddHours(-24)), reporter, now), "up to 24 hours after upload");
        Expect(!ReportEvidencePolicy.Linkable(Upload(i => i.CreatedAt = now.AddHours(-24).AddSeconds(-1)), reporter, now), "not after 24 hours");
        Expect(!ReportEvidencePolicy.Linkable(Upload(i => i.CreatedAt = now.AddHours(1)), reporter, now), "not with a creation time in the future");

        // The shape of a report's list.
        Expect(ReportEvidencePolicy.ValidShape(null) && ReportEvidencePolicy.ValidShape([]), "no images is a valid report");
        Expect(ReportEvidencePolicy.ValidShape([Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()]), "three images");
        Expect(!ReportEvidencePolicy.ValidShape([Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()]), "never four");
        var twice = Guid.NewGuid();
        Expect(!ReportEvidencePolicy.ValidShape([twice, twice]), "never the same image twice");
        Expect(!ReportEvidencePolicy.ValidShape([Guid.Empty]), "never an empty id");

        // What the reporter reads: checking, ready or unusable, and a blocked image reads like any refusal.
        Expect(ReportEvidencePolicy.ReporterState(Upload()) == "checking", "checking while screening runs");
        Expect(ReportEvidencePolicy.ReporterState(Upload(i => i.Status = MediaStatus.Passed)) == "ready"
            && ReportEvidencePolicy.ReporterState(Upload(i => i.Status = MediaStatus.Uncertain)) == "ready", "ready once passed or only flagged (the reporter isn't told it was flagged)");
        Expect(ReportEvidencePolicy.ReporterState(Upload(i => i.Status = MediaStatus.Blocked)) == ReportEvidencePolicy.ReporterState(Upload(i => i.Status = MediaStatus.Rejected))
            && ReportEvidencePolicy.ReporterState(Upload(i => i.Status = MediaStatus.Blocked)) == "unusable", "procedure §4: blocked reads exactly like any other refusal");
        Expect(ReportEvidencePolicy.ReporterState(Upload(i => (i.Status, i.RemovedAt) = (MediaStatus.Passed, now))) == "unusable", "a removed one can't be used");

        // What staff read on the case.
        Expect(ReportEvidencePolicy.StaffState(Upload()) == "checking", "staff: checking");
        Expect(ReportEvidencePolicy.StaffState(Upload(i => (i.Status, i.ObjectKey) = (MediaStatus.Passed, MediaKeys.ReportEvidence(i.Id)))) == "ready", "staff: ready");
        Expect(ReportEvidencePolicy.StaffState(Upload(i => (i.Status, i.ObjectKey) = (MediaStatus.Uncertain, MediaKeys.ReportEvidence(i.Id)))) == "flagged", "staff: flagged");
        Expect(ReportEvidencePolicy.StaffState(Upload(i => (i.Status, i.ObjectKey) = (MediaStatus.Blocked, MediaKeys.Evidence(i.Id)))) == "withheld", "staff: a blocked one is withheld");
        Expect(ReportEvidencePolicy.StaffState(Upload(i => (i.Status, i.ObjectKey, i.RemovedAt) = (MediaStatus.Blocked, MediaKeys.Evidence(i.Id), now))) == "withheld", "staff: withheld even once removed");
        Expect(ReportEvidencePolicy.StaffState(Upload(i => (i.Status, i.ObjectKey) = (MediaStatus.Removed, null))) == "removed" && ReportEvidencePolicy.StaffState(null) == "removed", "staff: removed under retention");
        // PR 757 review: removed (say, the reporter deleted their account) but screened and still kept for the case: staff can open it.
        Expect(ReportEvidencePolicy.StaffState(Upload(i => (i.Status, i.ObjectKey, i.RemovedAt, i.ScreenedAt) = (MediaStatus.Removed, MediaKeys.ReportEvidence(i.Id), now, now))) == "retained",
            "staff: a screened image kept for the case after removal is retained and openable");
        Expect(ReportEvidencePolicy.StaffState(Upload(i => (i.Status, i.RemovedAt) = (MediaStatus.Removed, now))) == "removed", "staff: one removed before screening never opens");
        Expect(ReportEvidencePolicy.StaffState(Upload(i => (i.Status, i.ObjectKey, i.RemovedAt, i.ScreenedAt) = (MediaStatus.Passed, MediaKeys.ReportEvidence(i.Id), now, now))) == "retained",
            "staff: a passed one whose removal is still being processed is retained, not ready");
        Expect(!MediaPolicy.CaseReviewable(Upload()) && !MediaPolicy.CaseReviewable(Upload(i => (i.Status, i.ScreenedAt) = (MediaStatus.Blocked, now))),
            "the case view never opens a pending or blocked image");

        // Its private place in the store.
        var media = Guid.NewGuid();
        Expect(MediaKeys.ReportEvidence(media) == $"reports/{media:N}" && MediaKeys.Valid(MediaKeys.ReportEvidence(media)), "its own private store prefix");

        // The words the forms show (the same in the report dialog and on the serious-incident page).
        Expect(ReportFollowUpText.ImagesLabel == "Add images (up to 3)", "the control's label");
        Expect(ReportFollowUpText.ImagesPrivacy == "Only Swoovr's safety team sees these images, never the person you're reporting.", "who sees them");
        Expect(ReportFollowUpText.ImageState("checking") == "Checking…" && ReportFollowUpText.ImageState("ready") == "Ready" && ReportFollowUpText.ImageState("unusable") == "Couldn't be used",
            "each state in plain words");
        Expect(ReportFollowUpText.ImageRefusal(ProblemCodes.ReportAttachmentLimit).Contains("still send your report"), "the daily limit never stops the report itself");
        Expect(ReportFollowUpText.ImageRefusal("anything-else") == ReportFollowUpText.ImageRefusal(ProblemCodes.PhotoRefused), "refusals never say why beyond type and size");
        // PR 757 review: the picker never asks Blazor for a fixed number of files (GetMultipleFiles throws past its maximum, before
        // the "up to 3" message); it asks for exactly as many as were picked, then keeps the room left. The browser suite picks 11.
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Swoovr.sln"))) root = Path.GetDirectoryName(root) ?? throw new Exception("Swoovr.sln not found above the checks.");
        var picker = File.ReadAllText(Path.Combine(root, "src/Swoovr.Web.Client/Moderation/ReportImages.razor"));
        var calls = System.Text.RegularExpressions.Regex.Matches(picker, @"GetMultipleFiles\(([^)]*\)?)\)").Select(m => m.Groups[1].Value).ToList();
        Expect(calls.Count == 1 && calls[0].Contains("e.FileCount") && picker.Contains(".Take(Math.Max(0, room))"), "the picker asks for exactly the files picked, then keeps the room left");
        // D518 (Q213): the picker sends every uploaded image the reporter kept, unusable ones included; the API leaves out the rest.
        var ids = System.Text.RegularExpressions.Regex.Match(picker, @"public List<Guid>\? Ids => ([^;]*);").Groups[1].Value;
        Expect(ids.Contains("i.Id is not null") && !ids.Contains("State"), "D518: the ids sent never depend on the image's state");
        Console.WriteLine($"PASS report attachments: {checks} limit, state and wording checks.");
    }
}
