using Swoovr.Client;
using Swoovr.Contracts;
using Swoovr.Domain;

/// <summary>
/// Issue 831 (D545): reminders while a member is away. Threshold edges in whole UTC days (whatever the clock's offset), only
/// the highest threshold due, one key per threshold per absence, renewed activity, the 14-day spacing, the switch (on by
/// default), the channels and quiet hours, the words (no mode, no person, nothing about interest) and the notice gate.
/// </summary>
static class InactivityReminderChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Inactivity reminder check failed: " + what); checks++; }
        var seen = new DateTimeOffset(2026, 6, 1, 23, 50, 0, TimeSpan.Zero);
        DateTimeOffset Day(int days, int hour = 0, int minute = 0) => new DateTimeOffset(2026, 6, 1, hour, minute, 0, TimeSpan.Zero).AddDays(days);

        Expect(InactivityPolicy.Thresholds.SequenceEqual([30, 60, 90, 180]), "30, 60, 90 and 180 days (CONFIRMED)");
        Expect(InactivityPolicy.RetentionReviewDays == 365, "the 365-day review is a documented number only");
        // Clock boundaries: whole UTC days from the day last seen, so 23:50 on day 0 counts as day 0.
        Expect(InactivityPolicy.Due(seen, Day(29, 23, 59)) is null, "nothing on day 29, even at 23:59");
        Expect(InactivityPolicy.Due(seen, Day(30)) == 30, "30 at 00:00 UTC on day 30");
        Expect(InactivityPolicy.Due(seen, Day(59, 23, 59)) == 30, "still 30 on day 59");
        Expect(InactivityPolicy.Due(seen, Day(60)) == 60 && InactivityPolicy.Due(seen, Day(89)) == 60, "60 from day 60");
        Expect(InactivityPolicy.Due(seen, Day(90)) == 90 && InactivityPolicy.Due(seen, Day(179)) == 90, "90 from day 90");
        Expect(InactivityPolicy.Due(seen, Day(180)) == 180 && InactivityPolicy.Due(seen, Day(365)) == 180 && InactivityPolicy.Due(seen, Day(900)) == 180,
            "180 is the last: nothing new at 365 or later");
        Expect(InactivityPolicy.Due(seen, Day(75)) == 60, "first reached at 75 days: only the 60-day one is due, never 30 as well");
        foreach (var offset in new[] { -11, 0, 9.5, 14 })
            Expect(InactivityPolicy.Due(seen.ToOffset(TimeSpan.FromHours(offset)), Day(30).ToOffset(TimeSpan.FromHours(-offset))) == 30
                && InactivityPolicy.Due(seen.ToOffset(TimeSpan.FromHours(offset)), Day(30).AddMinutes(-1).ToOffset(TimeSpan.FromHours(offset))) is null,
                $"UTC days whatever the offset ({offset})");

        // Idempotent keys: one per threshold per absence; renewed activity gives new keys.
        Expect(InactivityPolicy.Dedupe(seen, 30) == InactivityPolicy.Dedupe(seen.AddMinutes(5), 30), "the same absence and threshold, the same key");
        Expect(InactivityPolicy.Dedupe(seen, 30) != InactivityPolicy.Dedupe(seen, 60), "each threshold its own key");
        Expect(InactivityPolicy.Dedupe(seen, 30) != InactivityPolicy.Dedupe(seen.AddDays(40), 30), "a new absence starts over");
        Expect(InactivityPolicy.Dedupe(seen, 180).Length <= 64 && InactivityPolicy.Dedupe(seen, 180).EndsWith(":180", StringComparison.Ordinal), "fits the column; ends with the threshold");
        Expect(InactivityPolicy.Handled(Day(30, 9), Day(30, 10)) && !InactivityPolicy.Handled(Day(30, 9), seen) && !InactivityPolicy.Handled(Day(30, 9), null),
            "handled once the member has used Swoovr after it");
        Expect(InactivityPolicy.TooSoon(Day(30), Day(43, 23)) && !InactivityPolicy.TooSoon(Day(30), Day(44)) && !InactivityPolicy.TooSoon(null, Day(30)), "14 days apart");

        // The switch, channels and quiet hours.
        Expect(new NotificationSettings().InactivityReminders, "on by default");
        Expect(!NotificationPolicy.KindOn(new NotificationSettings { InactivityReminders = false }, NotificationKind.InactivityReminder), "its own switch");
        NotificationFacts Facts(bool quiet = false, bool barred = false, bool on = true) =>
            new(NotificationKind.InactivityReminder, true, barred, false, true, on, false, quiet, true, true);
        Expect(NotificationPolicy.Decide(Facts()) == new NotificationDecision(true, NotificationPolicy.Send, NotificationPolicy.Send), "centre, push and email");
        Expect(NotificationPolicy.Decide(Facts(on: false)) == new NotificationDecision(true, NotificationPolicy.Off, NotificationPolicy.Off), "off: no push or email");
        Expect(NotificationPolicy.Decide(Facts(quiet: true)) == new NotificationDecision(true, NotificationPolicy.Quiet, NotificationPolicy.Quiet), "quiet hours hold it");
        Expect(NotificationPolicy.Decide(Facts(barred: true)) == NotificationDecision.None, "never to a barred member");

        // Words: no mode, no person, no count and nothing about interest; it offers the pause.
        foreach (var previews in new[] { true, false })
            Expect(NotificationPolicy.Push(NotificationKind.InactivityReminder, previews, "Fictional Ana", "Dating", "x", null) == ("Swoovr", InactivityPolicy.ReminderLine),
                "the same private line on every lock screen");
        var (subject, body) = NotificationPolicy.Email(NotificationKind.InactivityReminder);
        foreach (var words in new[] { InactivityPolicy.ReminderLine, body, subject, NotificationText.AwayHelp })
        {
            foreach (var banned in new[] { "dating", "Dating", "interested", "someone", "Someone", "liked", "match", "waiting for you", "Fictional" })
                Expect(!words.Contains(banned, StringComparison.Ordinal), $"no \"{banned}\" in \"{words[..Math.Min(30, words.Length)]}…\"");
        }
        Expect(InactivityPolicy.ReminderLine.Contains("pause", StringComparison.Ordinal) && InactivityPolicy.ReminderLine.Contains("resume", StringComparison.Ordinal), "offers the pause, and resuming");
        Expect(body.Contains(InactivityPolicy.EmailWhat, StringComparison.Ordinal) && subject == "Something new on Swoovr", "the email says only what kind of thing is waiting");
        Expect(NotificationText.KindLabel("inactivityReminder") == "Your profile", "labelled with the profile");

        // Settings: an older client omits it (kept); the view round-trips it.
        Expect(new NotificationSettingsUpdate(null, null, null, null, null, null, null, null, null, null, null, null).InactivityReminders is null, "an older client's update omits it (kept)");
        var view = new NotificationSettingsView(true, true, true, true, true, true, true, null, null, "UTC", [], true, 0) with { InactivityReminders = false };
        Expect(NotificationText.Update(view).InactivityReminders == false && new NotificationSettingsView(true, true, true, true, true, true, true, null, null, "UTC", [], true, 0).InactivityReminders,
            "the switch round-trips; on by default");

        // The notice gate (Q228).
        Expect(!PrivacyNoticeVersion.CoversInactivityReminders("0.26, 3 December 2026", new(2027, 1, 10)), "not with notice 0.26");
        Expect(PrivacyNoticeVersion.InactivityRemindersFrom == new Version(0, 27), "0.27, with Q217, Q226 and Q227");
        Console.WriteLine($"PASS: inactivity reminders ({checks}).");
    }
}
