using Swoovr.Client;
using Swoovr.Contracts;
using Swoovr.Domain;

/// <summary>
/// Issue 839 (D543): the private post-meet-up question. When it opens and closes, what an answer may hold, the private line on
/// every lock screen and in the centre, its own switch, no email, the sensitive-view classification of Admin's routes, and
/// the production gate on a notice that describes it (Q226).
/// </summary>
static class MeetupFeedbackChecks
{
    public static void Run()
    {
        var checks = 0;
        void Check(string name, bool ok) { if (!ok) throw new Exception("Meetup feedback: " + name); checks++; }
        var now = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        Meetup Plan(MeetupStatus status, DateTimeOffset starts, int? minutes = 60, DateTimeOffset? answered = null, bool accepted = true) =>
            new() { Id = Guid.NewGuid(), Status = status, StartsAt = starts, DurationMinutes = minutes, AnsweredAt = answered, AcceptedAt = accepted ? starts.AddDays(-1) : null };

        var met = Plan(MeetupStatus.Accepted, now.AddHours(-5));
        Check("opens three hours after the planned end", MeetupFeedbackPolicy.DueAt(met) == now.AddHours(-1) && MeetupFeedbackPolicy.Open(met, now));
        Check("not before", !MeetupFeedbackPolicy.Open(Plan(MeetupStatus.Accepted, now.AddHours(-3)), now));
        Check("no length is taken as two hours", MeetupFeedbackPolicy.DueAt(Plan(MeetupStatus.Accepted, now, null)) == now.AddHours(5));
        Check("closes 14 days later", !MeetupFeedbackPolicy.Open(met, now.AddDays(14)) && MeetupFeedbackPolicy.Open(met, now.AddDays(13)));
        foreach (var status in new[] { MeetupStatus.Pending, MeetupStatus.Declined, MeetupStatus.Withdrawn, MeetupStatus.Superseded })
            Check($"{status} never happened", !MeetupFeedbackPolicy.Open(Plan(status, now.AddHours(-5)), now));
        Check("called off before it started never happened", !MeetupFeedbackPolicy.Happened(Plan(MeetupStatus.Cancelled, now.AddHours(-5), answered: now.AddHours(-6))));
        Check("called off after it started (a later block or disconnect) still happened", MeetupFeedbackPolicy.Happened(Plan(MeetupStatus.Cancelled, now.AddHours(-5), answered: now.AddHours(-1))));
        // PR 914 review: an invitation never accepted doesn't count, even when a later disconnect or ended chat calls it off
        // after its start (the call-off overwrites the answer time).
        Check("an invitation never accepted, called off after its start, never happened", !MeetupFeedbackPolicy.Happened(Plan(MeetupStatus.Cancelled, now.AddHours(-5), answered: now.AddHours(-1), accepted: false)));
        Check("nor counts while it waits", !MeetupFeedbackPolicy.Open(Plan(MeetupStatus.Accepted, now.AddHours(-5), accepted: false), now));
        MeetingSafetySession Session(MeetingSafetyStatus status, DateTimeOffset? closed) => new() { Status = status, ClosedAt = closed };
        Check("no session, or one closed normally, allows the question",
            MeetupFeedbackPolicy.SessionAllows(null) && MeetupFeedbackPolicy.SessionAllows(Session(MeetingSafetyStatus.HomeSafe, now)) && MeetupFeedbackPolicy.SessionAllows(Session(MeetingSafetyStatus.Ended, now)));
        Check("an incident in the session's history holds it back for good, even once expiry overwrote the status",
            !MeetupFeedbackPolicy.SessionAllows(Session(MeetingSafetyStatus.Expired, now), incident: true) && MeetupFeedbackPolicy.SessionAllows(Session(MeetingSafetyStatus.Expired, now)));
        Check("a running session holds it back", !MeetupFeedbackPolicy.SessionAllows(Session(MeetingSafetyStatus.Active, null)));
        // PR 914 review round 3: several sessions from one meet-up; every one must allow it, whichever is newest.
        Check("every linked session must allow it", MeetupFeedbackPolicy.SessionsAllow([], _ => false)
            && MeetupFeedbackPolicy.SessionsAllow([Session(MeetingSafetyStatus.HomeSafe, now), Session(MeetingSafetyStatus.Ended, now)], _ => false)
            && !MeetupFeedbackPolicy.SessionsAllow([Session(MeetingSafetyStatus.HomeSafe, now), Session(MeetingSafetyStatus.Active, null)], _ => false)
            && !MeetupFeedbackPolicy.SessionsAllow([Session(MeetingSafetyStatus.HomeSafe, now), Session(MeetingSafetyStatus.Expired, now)], _ => true));
        // PR 914 review: one question per meet-up. While the feature is on, a session started from the meet-up asks nothing of its
        // own; a session question already answered or dismissed (the feature was off) means no meet-up question either.
        Check("an answered session question means no meet-up question", !MeetupFeedbackPolicy.SessionAllows(new() { Status = MeetingSafetyStatus.HomeSafe, ClosedAt = now, PrivateFeedback = "Fictional" })
            && !MeetupFeedbackPolicy.SessionAllows(new() { Status = MeetingSafetyStatus.HomeSafe, ClosedAt = now, AfterPromptDismissedAt = now }));
        var linked = new MeetingSafetySession { Status = MeetingSafetyStatus.HomeSafe, ClosedAt = now.AddHours(-3), FinalCheckInAt = now.AddHours(-3), MeetupId = Guid.NewGuid() };
        Check("with the feature on, a linked session asks nothing of its own", !MeetingSafetyPolicy.AfterPrompt(linked, now, meetupAsks: true));
        Check("with it off (production today), the session still asks", MeetingSafetyPolicy.AfterPrompt(linked, now, meetupAsks: false) && MeetingSafetyPolicy.AfterPrompt(linked, now));
        Check("an unlinked session always asks", MeetingSafetyPolicy.AfterPrompt(new() { Status = MeetingSafetyStatus.HomeSafe, ClosedAt = now.AddHours(-3), FinalCheckInAt = now.AddHours(-3) }, now, meetupAsks: true));
        Check("a help request or missed check-in holds it back",
            !MeetupFeedbackPolicy.SessionAllows(Session(MeetingSafetyStatus.HelpRequested, now)) && !MeetupFeedbackPolicy.SessionAllows(Session(MeetingSafetyStatus.MissedCheckIn, now)));

        Check("the choices", MeetupFeedbackPolicy.Parse("safe") == MeetupFeedbackChoice.Safe && MeetupFeedbackPolicy.Parse("off") == MeetupFeedbackChoice.Off
            && MeetupFeedbackPolicy.Parse("report") == MeetupFeedbackChoice.Report && MeetupFeedbackPolicy.Parse("dismiss") == MeetupFeedbackChoice.Dismissed
            && MeetupFeedbackPolicy.Parse("5 stars") is null && MeetupFeedbackPolicy.Parse(null) is null);
        Check("a note only with off or report", MeetupFeedbackPolicy.ValidNote(MeetupFeedbackChoice.Off, "Fictional note") && MeetupFeedbackPolicy.ValidNote(MeetupFeedbackChoice.Report, "Fictional")
            && !MeetupFeedbackPolicy.ValidNote(MeetupFeedbackChoice.Safe, "Fictional") && !MeetupFeedbackPolicy.ValidNote(MeetupFeedbackChoice.Dismissed, "Fictional")
            && MeetupFeedbackPolicy.ValidNote(MeetupFeedbackChoice.Safe, null) && MeetupFeedbackPolicy.ValidNote(MeetupFeedbackChoice.Safe, "  "));
        Check("up to 500 characters, no control characters", MeetupFeedbackPolicy.ValidNote(MeetupFeedbackChoice.Off, new string('x', 500))
            && !MeetupFeedbackPolicy.ValidNote(MeetupFeedbackChoice.Off, new string('x', 501)) && !MeetupFeedbackPolicy.ValidNote(MeetupFeedbackChoice.Off, "bad\u0007"));
        Check("a safe answer keeps no note", MeetupFeedbackPolicy.KeptNote(MeetupFeedbackChoice.Safe, "x") is null && MeetupFeedbackPolicy.KeptNote(MeetupFeedbackChoice.Off, "  a   b ") == "a b");

        // Notifications: its own switch, push under quiet hours, never email, never a barred member; one private line.
        NotificationFacts Facts(bool quiet = false, bool barred = false, bool kindOn = true) =>
            new(NotificationKind.MeetupFeedback, true, barred, false, true, kindOn, false, quiet, true, true, false);
        Check("may push, never emails", NotificationPolicy.Decide(Facts()) == new NotificationDecision(true, NotificationPolicy.Send, NotificationPolicy.NotForKind));
        Check("quiet hours hold the push", NotificationPolicy.Decide(Facts(quiet: true)).Push == NotificationPolicy.Quiet);
        Check("never to a barred member", NotificationPolicy.Decide(Facts(barred: true)) == NotificationDecision.None);
        Check("its switch, on by default", NotificationPolicy.KindOn(new NotificationSettings(), NotificationKind.MeetupFeedback)
            && !NotificationPolicy.KindOn(new NotificationSettings { MeetupFeedback = false }, NotificationKind.MeetupFeedback));
        foreach (var previews in new[] { true, false })
            Check("the same private line on every lock screen", NotificationPolicy.Push(NotificationKind.MeetupFeedback, previews, "Fictional Ana", "Dating", "x", null) == ("Swoovr", MeetupFeedbackPolicy.PromptLine));
        foreach (var text in new[] { MeetupFeedbackPolicy.PromptLine, MeetupFeedbackText.Intro, MeetupFeedbackText.WhoSees, MeetupFeedbackText.OffHelp, MeetupFeedbackText.ReportHelp })
            Check("never a mode, a score or a rating: " + text, !text.Contains("Dating", StringComparison.OrdinalIgnoreCase) && !text.Contains("score", StringComparison.OrdinalIgnoreCase)
                && !text.Contains("star", StringComparison.OrdinalIgnoreCase));
        Check("says who sees what", MeetupFeedbackText.WhoSees.Contains("Trust & Safety") && MeetupFeedbackText.WhoSees.Contains("never told"));
        Check("it files under Meet-ups", NotificationText.KindLabel("meetupFeedback") == "Meet-ups");
        var view = new NotificationSettingsView(true, true, true, true, true, true, true, null, null, "UTC", [], true, 0);
        Check("the switch round-trips", view.MeetupFeedback && NotificationText.Update(view with { MeetupFeedback = false }).MeetupFeedback == false);
        Check("an older client's update omits it (kept)", new NotificationSettingsUpdate(null, null, null, null, null, null, null, null, null, null, null, null).MeetupFeedback is null);
        Check("serious incidents go to their own form, with the session",
            MeetupFeedbackText.SeriousPath(new(Guid.Empty, Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Empty, Guid.Parse("22222222-2222-2222-2222-222222222222"), "Coffee", "Fictional", now))
            == "/me/safety/report?type=conversation&id=11111111-1111-1111-1111-111111111111&meeting=22222222-2222-2222-2222-222222222222");

        // Admin: the list is a query, one answer a view, the counts not logged.
        var id = Guid.NewGuid();
        Check("reading one is a sensitive view", StaffAccessPolicy.Classify("GET", $"/api/admin/meetup-feedback/{id}", 200) is ("meetup-feedback", var rid, "view") && rid == id.ToString());
        Check("the list is a sensitive query", StaffAccessPolicy.Classify("GET", "/api/admin/meetup-feedback", 200) is ("meetup-feedback", null, "query"));
        Check("marking it is a change", StaffAccessPolicy.Classify("POST", $"/api/admin/meetup-feedback/{id}/review", 200) is ("meetup-feedback", _, "change"));
        Check("counts aren't a view", StaffAccessPolicy.Classify("GET", "/api/admin/meetup-feedback/counts", 200) is null);

        // Q226: production waits for the notice revision that describes it.
        Check("waits for notice 0.27 in force", !PrivacyNoticeVersion.CoversMeetupFeedback("0.26, 3 December 2026", new(2027, 1, 1))
            && !PrivacyNoticeVersion.CoversMeetupFeedback("0.27, 10 January 2027", new(2027, 1, 9)) && PrivacyNoticeVersion.CoversMeetupFeedback("0.27, 10 January 2027", new(2027, 1, 10)));
        Console.WriteLine($"PASS: private post-meet-up feedback ({checks} checks).");
    }
}
