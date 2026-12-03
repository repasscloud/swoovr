using Swoovr.Client;
using Swoovr.Contracts;
using Swoovr.Domain;

/// <summary>
/// D487 (issue 719, DEFAULT): one report dialog everywhere, and a "we've received your report" note in the notification
/// centre. These checks cover the rules and the source: the international help (no country's number written into the form),
/// the confirmation with its reference, the centre-only note keyed by report, and every report entry point (profile, photo,
/// chat header, message menu, photo viewer) opening ReportDialog instead of an in-place form. The owned report-dialog browser
/// suite checks the rendered dialog and the real endpoint (one note per report, the reference returned).
/// </summary>
static class ReportDialogChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Report dialog check failed: " + what); checks++; }

        // The centre note: one per report (the dedupe key is the report), centre only, also for a barred reporter.
        var first = Guid.NewGuid();
        Expect(ReportReceivedNotice.Dedupe(first) == ReportReceivedNotice.Dedupe(first), "the dedupe key is stable for one report, so a repeat can't add a second note");
        Expect(ReportReceivedNotice.Dedupe(first) != ReportReceivedNotice.Dedupe(Guid.NewGuid()), "each report gets its own note");
        Expect(ReportReceivedNotice.Dedupe(first).Length <= 64, "the key fits notifications.dedupe_key (64)");
        var decision = NotificationPolicy.Decide(new(NotificationKind.ReportReceived, true, false, false, true, true, false, false, true, true));
        Expect(decision.Centre && decision.Push == NotificationPolicy.NotForKind && decision.Email == NotificationPolicy.NotForKind, "the note is a centre item only");
        Expect(NotificationPolicy.Decide(new(NotificationKind.ReportReceived, true, true, false, true, true, false, false, true, true)).Centre, "a barred reporter still sees it");
        Expect(ReportReceivedNotice.Link == "/me/standing", "the note opens Account standing");
        Expect(ReportReceivedNotice.Title("SW-ABC234").Contains("(SW-ABC234)") && ReportReceivedNotice.Title(null).StartsWith("We've received your report and will look into it."),
            "the note says it was received, with the reference when there is one");

        // The confirmation and the emergency line: plain, one sentence per line, no country written in.
        var received = ReportFollowUpText.Received("SW-ABC234");
        Expect(received[0] == "Thanks. We've received your report (SW-ABC234)." && received.Count == 3, "the confirmation names the reference, a sentence per line");
        Expect(ReportFollowUpText.Received(null)[0] == "Thanks. We've received your report.", "and reads well without one");
        Expect(ReportFollowUpText.Emergency(null) == "If you're in immediate danger, contact your local emergency services now.", "no number without a checked pack");
        Expect(ReportFollowUpText.Emergency("112") == "If you're in immediate danger, call 112 now.", "the pack's number when there is one");
        SafetyResourceView Emergency(string display, DateOnly? verified) => new(Guid.NewGuid(), "emergency", "Emergency", "Police, fire, ambulance", "112", display, null, null, "en", 1, verified);
        SafetyPack Pack(string readiness, bool stale, params SafetyResourceView[] resources) => new("DE", "Germany", "manual", readiness, stale, 1, null, null, DateTimeOffset.UtcNow, resources, []);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Expect(SafetyEmergency.Number(Pack("ready", false, Emergency("112", today))) == "112", "a ready, current pack gives its checked emergency number");
        Expect(SafetyEmergency.Number(Pack("demo", false, Emergency("112", today))) is null, "a demonstration pack never does");
        Expect(SafetyEmergency.Number(Pack("ready", true, Emergency("112", today))) is null, "nor a stale one");
        Expect(SafetyEmergency.Number(Pack("ready", false, Emergency("112", null))) is null, "nor an unchecked contact");
        Expect(SafetyEmergency.Number(null) is null, "no pack, no number");
        Expect(ReportFollowUpText.SeriousPath("message", "abc") == "/me/safety/report?type=message&id=abc" && ReportFollowUpText.SeriousPath("photo", "abc") == "/me/safety#serious",
            "the serious-incident link keeps the subject where that page takes one");
        Expect(new MyReportView(Guid.Empty, "profile", "spam", "submitted", DateTimeOffset.UtcNow, Reference: "SW-ABC234").Reference == "SW-ABC234", "the API's report view carries the reference");

        // Source: the form carries no country's number, and every entry point opens the one dialog.
        var root = Root();
        string Read(string file) => File.ReadAllText(Path.Combine(root, file));
        var form = Read("src/Swoovr.Web.Client/Moderation/ReportForm.razor");
        Expect(!System.Text.RegularExpressions.Regex.IsMatch(form, @"(?<![\d,])000(?!\d)") && !form.Contains("Australia"), "no country-specific emergency text in the report form");
        Expect(form.Contains("href=\"/me/safety\"") && form.Contains("ReportFollowUpText.Emergency(emergency)"), "the form links the member's country's contacts and uses the pack's line");
        Expect(!form.Contains("data-report-open") && !form.Contains("InDialog"), "no extra Report step and no in-place form mode");
        // Issue 819 (owner): three steps (reason, details, block and send), each reason a button that moves on, Enter on an
        // earlier step moves on instead of sending, and the images stay mounted across steps so uploads keep going.
        Expect(!form.Contains("<select") && form.Contains("data-report-category=\"@c.Id\"") && form.Contains("ChooseAsync(c.Id)"), "no reason drop-down: one button per reason");
        Expect(form.Contains("data-report-step-reason") && form.Contains("data-report-step-details") && form.Contains("data-report-step-send") && form.Contains("Step @step of 3"), "three steps with a step count");
        Expect(form.Contains("step < 3 ? GoAsync(step + 1) : SendAsync()"), "only the last step sends");
        Expect(form.Contains("hidden=\"@(step != 2)\"") && form.IndexOf("<ReportImages", StringComparison.Ordinal) > form.IndexOf("data-report-step-details", StringComparison.Ordinal)
            && !form[..form.IndexOf("<ReportImages", StringComparison.Ordinal)].Contains("@if (step"), "the images stay mounted (hidden, not removed) between steps");
        var init = form[form.IndexOf("protected override async Task OnInitializedAsync()", StringComparison.Ordinal)..];
        init = init[..init.IndexOf("\n    }", StringComparison.Ordinal)];
        Expect(init.Contains("_ = ShowEmergencyAsync();") && !init.Contains("await country") && !init.Contains("emergency ="),
            "PR 732 review: the reasons never wait on the safety lookup (it runs on its own and re-renders when done)");
        var dialog = Read("src/Swoovr.Web.Client/Moderation/ReportDialog.razor");
        Expect(dialog.Contains("<MemberDialog") && dialog.Contains("<ReportForm"), "ReportDialog is the member dialog around the form");
        var chat = Read("src/Swoovr.Web.Client/Messaging/ConversationPanel.razor");
        Expect(!chat.Contains("<ReportForm") && !chat.Contains("data-chat-report-") && chat.Contains("<ReportDialog"), "the chat reports through the dialog, not a panel in the thread");
        Expect(chat.Contains("OpenReport(\"conversation\", Id)") && chat.Contains("OpenReport(\"message\", m.Id)"), "the header and message menu attach the conversation and message");
        var person = Read("src/Swoovr.Web.Client/Profiles/PersonPanel.razor");
        // D525 (Q208) and issue 818 (D539): the voice introduction and the social links are subjects on the page too, through the same dialog.
        Expect(!person.Contains("<ReportForm") && person.Split("<ReportDialog").Length - 1 == 4 && person.Contains("SubjectType=\"voice\"") && person.Contains("SubjectType=\"socialLink\""), "the profile, its photos, its voice introduction and its social links use the same dialog");
        var endpoint = Read("src/Swoovr.Api/Moderation/ModerationEndpoints.cs");
        Expect(endpoint.Contains("Kind = NotificationKind.ReportReceived") && endpoint.Contains("DedupeKey = ReportReceivedNotice.Dedupe(report.Id)")
            && endpoint.IndexOf("NotificationKind.ReportReceived", StringComparison.Ordinal) < endpoint.IndexOf("await reportTransaction.CommitAsync", StringComparison.Ordinal),
            "the endpoint adds the note in the report's own transaction, keyed by the report");
        Expect(!endpoint[endpoint.IndexOf("Kind = NotificationKind.ReportReceived", StringComparison.Ordinal)..].Split('}')[0].Contains("ActorAccountId"), "the note has no actor: it never points to the reported member");

        Console.WriteLine($"PASS: one report dialog and report-received note (D487, issue 719), {checks} checks; the report-dialog browser suite checks the page and endpoint.");
    }

    static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Swoovr.sln"))) return dir.FullName;
        throw new Exception("Report dialog checks need the repository (Swoovr.sln not found above the checks).");
    }
}
