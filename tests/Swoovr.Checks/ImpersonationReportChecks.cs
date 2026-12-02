using Swoovr.Client;
using Swoovr.Contracts;
using Swoovr.Domain;

/// <summary>
/// Issue 840 (D537, DEFAULT): dedicated impersonation reporting. The rules (which reasons may point to photos, how many, no
/// repeats), the wording (optional, no ID asked for, never who reported), the contracts (appended, defaults unchanged) and the
/// source: the profile dialog offers the photos it shows, the API checks them against the reported member and seals them,
/// staff can filter and open them, and nothing applies a sanction from a report. The persistence checks cover the database,
/// the owned report-dialog browser suite the page and endpoint.
/// </summary>
static class ImpersonationReportChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Impersonation report check failed: " + what); checks++; }

        // Reasons and photo rules.
        Expect(ReportPolicy.PhotoClaimCategories.SequenceEqual(["impersonating-me", "my-photos", "impersonating-other"]), "three dedicated reasons with stable ids");
        Expect(ReportPolicy.ImpersonationCategories.Contains("fake") && ReportPolicy.Impersonation("fake") && ReportPolicy.Impersonation("my-photos"), "the queue filter also finds the older fake-profile reason");
        Expect(!ReportPolicy.Impersonation("spam") && !ReportPolicy.Impersonation(null), "other reasons aren't impersonation");
        var one = new[] { Guid.NewGuid() };
        Expect(ReportPolicy.ClaimedPhotosAllowed("spam", null) && ReportPolicy.ClaimedPhotosAllowed("spam", []), "no photos is fine on any reason");
        Expect(!ReportPolicy.ClaimedPhotosAllowed("spam", one) && !ReportPolicy.ClaimedPhotosAllowed("fake", one), "photos only on a dedicated reason");
        Expect(ReportPolicy.PhotoClaimCategories.All(c => ReportPolicy.ClaimedPhotosAllowed(c, one)), "each dedicated reason may point to photos");
        Expect(ReportPolicy.ClaimedPhotosAllowed("my-photos", Enumerable.Range(0, ReportPolicy.ClaimedPhotosMax).Select(_ => Guid.NewGuid()).ToList())
            && !ReportPolicy.ClaimedPhotosAllowed("my-photos", Enumerable.Range(0, ReportPolicy.ClaimedPhotosMax + 1).Select(_ => Guid.NewGuid()).ToList()), "up to 20");
        Expect(!ReportPolicy.ClaimedPhotosAllowed("my-photos", [one[0], one[0]]) && !ReportPolicy.ClaimedPhotosAllowed("my-photos", [Guid.Empty]), "no repeats and no empty id");

        // Contracts: appended, with defaults, so older callers are unchanged.
        Expect(new ReportCategoryView("spam", "Spam").PhotoClaims == false && new ReportCategoryView("my-photos", "Using my photos", true, true).PhotoClaims, "the reason says whether photos can be named");
        Expect(new NewReport("profile", "x", "spam", null, false).PhotoIds is null, "a report names no photos unless asked");
        Expect(new CaseSummaryView(Guid.Empty, Guid.Empty, null, "open", "support", "normal", 1, default, default, false).Impersonation == false, "a case isn't impersonation by default");

        // Wording: optional, never ID, never who reported. One sentence per line.
        Expect(ReportFollowUpText.PhotoClaimsLegend("impersonating-me") == "Which photos are of you? (optional)" && ReportFollowUpText.PhotoClaimsLegend("my-photos") == "Which photos are of you? (optional)"
            && ReportFollowUpText.PhotoClaimsLegend("impersonating-other") == "Which photos aren't of them? (optional)", "the question follows the reason and says optional");
        Expect(ReportFollowUpText.PhotoClaimsPrivacy == "They won't be told who reported them or which photos you chose.", "the reporter is told they stay unnamed");
        Expect(ReportFollowUpText.NoIdNeeded.SequenceEqual(["You don't need to send any ID.", "If we need more, Swoovr support will ask you."]), "no ID asked for; more only through support");
        Expect(ReportFollowUpText.PhotoClaimLabel(2, 5) == "Photo 2 of 5", "each tile has an accessible name");
        foreach (var signedIn in new[] { true, false })
            Expect(ReportFollowUpText.Impersonation(signedIn).All(l => (l.Count(c => c is '.' or '?') == 1) && (l.EndsWith('.') || l.EndsWith('?'))), "one sentence per line on Safety & Support");
        Expect(ReportFollowUpText.Impersonation(false).Contains("You don't need to send any ID.") && ReportFollowUpText.Impersonation(false).Any(l => l.Contains("Report to Swoovr")),
            "a non-member goes to Swoovr support, with no ID up front");
        Expect(ReportFollowUpText.Impersonation(true).Any(l => l.Contains("Pretending to be me") && l.Contains("Using my photos")), "a member is pointed to the reasons by name");

        // Source.
        var root = Root();
        string Read(string file) => File.ReadAllText(Path.Combine(root, file));
        var form = Read("src/Swoovr.Web.Client/Moderation/ReportForm.razor");
        Expect(form.Contains("data-report-photo-claims") && form.Contains("ReportFollowUpText.NoIdNeeded") && form.Contains("PhotoClaims == true"), "the dialog offers photos only on a reason that takes them, and says no ID is needed");
        Expect(form.Contains("PhotoIds: photoIds") && form.Contains("ClaimsPhotos && claimed.Count > 0"), "photos are sent only with an impersonation reason");
        var person = Read("src/Swoovr.Web.Client/Profiles/PersonPanel.razor");
        Expect(person.Contains("Photos=\"@(IsBot ? null : Gallery?.Select(g => g.Photo).ToList())\""), "the profile's dialog offers the photos it shows (none for a bot)");
        var endpoint = Read("src/Swoovr.Api/Moderation/ModerationEndpoints.cs");
        Expect(endpoint.Contains("ReportPolicy.ClaimedPhotosAllowed(category.Id, request.PhotoIds)") && endpoint.Contains("ImpersonationReports.ClaimedPhotosAsync(db, subjectAccount, request.PhotoIds"),
            "the API checks the reason and the reported member's photos");
        Expect(endpoint.IndexOf("ImpersonationReports.ClaimedPhotosAsync", StringComparison.Ordinal) < endpoint.IndexOf("var report = new Report", StringComparison.Ordinal), "before anything is written");
        Expect(endpoint.Contains("ImpersonationReports.EvidenceKind") && endpoint.Contains("[.. claimed.Select(p => p.Id)]"), "the named photos are sealed with their media ids");
        var reportFlow = endpoint[endpoint.IndexOf("private static async Task<IResult> ReportAsync", StringComparison.Ordinal)..];
        reportFlow = reportFlow[..reportFlow.IndexOf("private static async Task PreserveAsync", StringComparison.Ordinal)];
        Expect(!reportFlow.Contains("db.Sanctions.Add") && !reportFlow.Contains("new Sanction") && !reportFlow.Contains("MemberNotices.Add"), "a report never applies a sanction or notice by itself");
        Expect(!reportFlow.Contains("AccountId = subjectAccount, Kind = NotificationKind"), "and never notifies the reported member");
        var media = Read("src/Swoovr.Api/Media/MediaEndpoints.cs");
        Expect(media.Contains("e.Kind == Swoovr.Api.Moderation.ImpersonationReports.EvidenceKind"), "staff open a claimed photo only on the case whose evidence names it");
        var cases = Read("src/Swoovr.Admin/Components/Pages/Cases.razor");
        Expect(cases.Contains("data-cases-reason") && cases.Contains("c.Impersonation") && cases.Contains("data-case-impersonation"), "the queue can show impersonation cases only, and labels them");
        var safety = Read("src/Swoovr.Web/Components/Pages/SafetySupport.razor");
        Expect(safety.Contains("ReportFollowUpText.Impersonation(SignedIn)") && safety.Contains("data-safety-impersonation"), "Safety & Support points members and non-members to the right route");

        Console.WriteLine($"PASS: impersonation and stolen-photo reporting (issue 840, D537), {checks} checks; persistence and the report-dialog browser suite cover the database and page.");
    }

    static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Swoovr.sln"))) return dir.FullName;
        throw new Exception("Impersonation report checks need the repository (Swoovr.sln not found above the checks).");
    }
}
