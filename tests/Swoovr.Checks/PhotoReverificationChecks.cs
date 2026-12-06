using Microsoft.Extensions.Configuration;
using Swoovr.Api.Profiles;
using Swoovr.Api.Verification;
using Swoovr.Client;
using Swoovr.Contracts;
using Swoovr.Domain;

/// <summary>
/// Issue 836 (D546): the Photo Verified age band (whole UTC days from the award, never a date, never the photo's capture date),
/// the grace period and appeal rules, the badge other members see versus the member's own view, the staff labels kept in step
/// with the API's codes, the notification lines (ids only, nothing punitive) and the wording that never promises safety.
/// </summary>
static class PhotoReverificationChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Photo reverification check failed: " + what); checks++; }
        var award = new DateTimeOffset(2026, 3, 1, 23, 30, 0, TimeSpan.Zero);
        DateTimeOffset Day(int n, int hour = 0) => new DateTimeOffset(2026, 3, 1, hour, 0, 0, TimeSpan.Zero).AddDays(n);

        // Bands: whole UTC days from the award day.
        Expect(PhotoReverificationPolicy.Band(award, Day(0, 23)) == "under-1-month" && PhotoReverificationPolicy.Band(award, Day(29, 23)) == "under-1-month", "under a month to day 29");
        Expect(PhotoReverificationPolicy.Band(award, Day(30)) == "1-3-months" && PhotoReverificationPolicy.Band(award, Day(90, 23)) == "1-3-months", "1 to 3 months from day 30 to day 90");
        Expect(PhotoReverificationPolicy.Band(award, Day(91)) == "3-6-months" && PhotoReverificationPolicy.Band(award, Day(181, 23)) == "3-6-months", "3 to 6 months from day 91 to day 181");
        Expect(PhotoReverificationPolicy.Band(award, Day(182)) == "6-12-months" && PhotoReverificationPolicy.Band(award, Day(364)) == "6-12-months", "6 to 12 months from day 182");
        Expect(PhotoReverificationPolicy.Band(award, new DateTimeOffset(2026, 3, 31, 9, 0, 0, TimeSpan.FromHours(10))) == "under-1-month",
            "a +10:00 clock on 31 March is still 30 March UTC: day 29");
        Expect(PhotoReverificationPolicy.Bands.All(b => AccountText.PhotoVerifiedAge(b) is { } text && text.StartsWith("Verified ")),
            "every band has member words");
        Expect(PhotoReverificationPolicy.Bands.Select(AccountText.PhotoVerifiedAge).All(t => !t!.Contains("taken", StringComparison.OrdinalIgnoreCase) && !t.Contains("20")),
            "band words carry no date and never say when a photo was taken");
        Expect(AccountText.PhotoVerifiedAge(null) is null && AccountText.PhotoVerifiedAge("2026-03-01") is null, "anything else shows nothing");

        // Never a safety promise; when it was checked, not when the photos were taken.
        var meaning = AccountText.BadgeMeaning("photoVerified");
        Expect(meaning.Contains("isn't a safety guarantee") && meaning.Contains("not when the photos were taken"), "the badge meaning separates check age from capture date and promises nothing");
        Expect(!meaning.Contains("safe to meet", StringComparison.OrdinalIgnoreCase) && !meaning.Contains("guaranteed", StringComparison.OrdinalIgnoreCase), "no safety claim");

        // Badges: other members get the band and no date; the member's own view keeps the date as well.
        var profile = new MemberProfile { AccountId = Guid.NewGuid(), PublicId = Guid.NewGuid(), DisplayName = "Fictional Reverify", AgeStatus = AgeStatus.Attested,
            PhotoStatus = VerificationStatus.Verified, PhotoCheckedAt = award, PhotoVerifiedUntil = PhotoVerificationPolicy.Until(award),
            IdStatus = VerificationStatus.Verified, IdCheckedAt = award };
        var others = ProfileEndpoints.Badges(profile, BadgePolicy.DefaultOrder, Day(40));
        var own = ProfileEndpoints.Badges(profile, BadgePolicy.DefaultOrder, Day(40), own: true);
        Expect(others.Single(b => b.Badge == "photoVerified") is { CheckedAt: null, Age: "1-3-months" }, "others: Photo Verified carries the band and no date");
        Expect(own.Single(b => b.Badge == "photoVerified") is { Age: "1-3-months" } mine && mine.CheckedAt == award, "own view: the band and the date");
        Expect(others.Single(b => b.Badge == "idVerified").Age is null, "only Photo Verified has a band");
        profile.PhotoStatus = VerificationStatus.Expired; profile.PhotoVerifiedUntil = null;
        Expect(ProfileEndpoints.Badges(profile, BadgePolicy.DefaultOrder, Day(40)).All(b => b.Badge != "photoVerified"), "an ended badge is simply absent");

        // Grace, lapse and appeal.
        PhotoReverificationRequest Request(DateTimeOffset due, ReverificationAppeal? appeal = null, DateTimeOffset? appealedAt = null) => new()
        {
            Id = Guid.NewGuid(), AccountId = Guid.NewGuid(), ReasonCode = "other", RequestedAt = due - PhotoReverificationPolicy.Grace, DueAt = due, State = ReverificationState.Open,
            AppealStatus = appeal, AppealedAt = appealedAt,
        };
        Expect(PhotoReverificationPolicy.Grace == TimeSpan.FromDays(PhotoReverificationLabels.GraceDays) && PhotoReverificationLabels.GraceDays == 14, "14 days (DEFAULT), the same number Admin shows");
        var due = Day(14, 12);
        Expect(!PhotoReverificationPolicy.Lapses(Request(due), false, due.AddTicks(-1)), "nothing before the due time");
        Expect(PhotoReverificationPolicy.Lapses(Request(due), false, due), "lapses at the due time");
        Expect(!PhotoReverificationPolicy.Lapses(Request(due), true, due.AddDays(3)), "a photo sent in time is decided first");
        Expect(!PhotoReverificationPolicy.Lapses(Request(due, ReverificationAppeal.Pending, Day(5)), false, due.AddDays(3)), "an appeal waiting holds the badge");
        Expect(PhotoReverificationPolicy.Lapses(Request(due, ReverificationAppeal.Upheld, Day(5)), false, due), "an upheld appeal lets it lapse at its (moved) due time");
        var closed = Request(due); closed.State = ReverificationState.Withdrawn;
        Expect(!PhotoReverificationPolicy.Lapses(closed, false, due.AddDays(30)) && !PhotoReverificationPolicy.CanAppeal(closed), "a closed request never lapses and can't be appealed");
        Expect(PhotoReverificationPolicy.CanAppeal(Request(due)) && !PhotoReverificationPolicy.CanAppeal(Request(due, ReverificationAppeal.Upheld, Day(5))), "one appeal only");
        Expect(PhotoReverificationPolicy.AfterUpheldAppeal == TimeSpan.FromDays(7), "at least 7 days after an upheld appeal (DEFAULT)");
        Expect(PhotoReverificationPolicy.ClosedRetention == TimeSpan.FromDays(730), "closed requests and flags go after 24 months (DEFAULT)");

        // Codes and labels in step; member wording never accuses.
        Expect(PhotoReverificationPolicy.Reasons.Keys.Order().SequenceEqual(PhotoReverificationLabels.Reasons.Select(r => r.Code).Order()), "reason codes match Admin's labels");
        Expect(PhotoReverificationPolicy.FlagReasons.SequenceEqual(PhotoReverificationLabels.Flags.Select(f => f.Code)), "flag codes match Admin's labels");
        Expect(PhotoReverificationPolicy.Reasons.Values.All(v => v.StartsWith("We'd like to check") && !v.Contains("report", StringComparison.OrdinalIgnoreCase)
            && !v.Contains("fake", StringComparison.OrdinalIgnoreCase)), "member reasons never mention a report or accuse");
        Expect(PhotoReverificationPolicy.Reasons.Keys.All(k => k.Length <= 32) && PhotoReverificationPolicy.FlagReasons.All(f => f.Length <= 16), "codes fit their columns");
        Expect(MediaReviewReasons.All.Any(r => r.Code == "REJECT_MISLEADING" && r.Decision == "reject") && PhotoReviewPolicy.MemberReason("REJECT_MISLEADING").Contains("as you are now"),
            "the review queue can take a misleading photo down with member words");

        // Notification lines: by dedupe key, private, nothing about who asked or why.
        var id = Guid.NewGuid().ToString("N");
        foreach (var key in new[] { "photo-reverify:", "photo-reverify-appeal:", "photo-reverify-ended:" })
            Expect(PhotoReverificationEndpoints.NotificationTitle(key + id) is { } line && line.Contains("Open Verification") && !line.Contains("report", StringComparison.OrdinalIgnoreCase),
                "a private centre line for " + key);
        Expect(PhotoReverificationEndpoints.NotificationTitle(null) is null && PhotoReverificationEndpoints.NotificationTitle("photo-verified:" + id) is null, "other Photo Verified notices keep their line");

        // The switch: both the Photo Verified switch and the reverification switch.
        static Microsoft.Extensions.Configuration.IConfiguration Config(bool photo, bool again) => new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [PhotoVerificationEndpoints.Switch] = photo.ToString(), [PhotoReverificationEndpoints.Switch] = again.ToString() }).Build();
        Expect(PhotoReverificationEndpoints.Enabled(Config(true, true)) && !PhotoReverificationEndpoints.Enabled(Config(true, false)) && !PhotoReverificationEndpoints.Enabled(Config(false, true)),
            "on only with Photo Verified and its own switch");
        Expect(PhotoReverificationEndpoints.Switch == "Verification:PhotoVerified:Reverification:Enabled", "the switch name the compose files and HostingPolicy use");
        // PR 920 review: the appeal queue (members' own statements) and every staff action are in the sensitive-access log.
        var member = Guid.NewGuid(); var request = Guid.NewGuid();
        Expect(StaffAccessPolicy.Classify("GET", "/api/admin/photo-reverification/appeals", 200) is ("photo-reverification", null, "query"),
            "reading the appeal queue is a sensitive query");
        Expect(StaffAccessPolicy.Classify("POST", $"/api/admin/photo-reverification/{request}/appeal-decision", 200) is ("photo-reverification", var decided, "change")
            && decided == request.ToString(), "an appeal decision is a sensitive change");
        Expect(StaffAccessPolicy.Classify("POST", $"/api/admin/accounts/{member}/photo-reverification", 200) is ("photo-reverification", var asked, "change")
            && asked == member.ToString()
            && StaffAccessPolicy.Classify("POST", $"/api/admin/accounts/{member}/photo-reverification/withdraw", 200) is ("photo-reverification", _, "change"),
            "requesting and withdrawing are sensitive changes");
        Expect(StaffAccessPolicy.Classify("GET", "/api/admin/photo-reverification/appeals", 403)?.Action == "refused", "a refused read is logged as refused");
        Console.WriteLine($"PASS: photo reverification ({checks}).");
    }
}
