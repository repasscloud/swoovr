/// <summary>
/// Privacy Notice 0.27 (D553), effective 6 December 2026: the owner's answers Q217.1 A (report images, #758), Q224.2 A (photos
/// in an open bot request, #893), Q226.1–226.2 A (private post-meet-up feedback, #839), Q227.1–227.2 A (recent activity and
/// activity filters, #830), Q228.1 A (reminders while a member is away, #831) and Q229.1 A (Photo Verified reverification,
/// #836) appear word for word, each where it belongs. Version, status, acknowledgement key, hash and the six production gates match.
/// </summary>
static class PrivacyNotice027Checks
{
    public const string ReportImages = "If you attach images to a report, we check them for malware and harmful content, only our safety team can see them, and we keep them with the report.";
    public const string HandoffMode = "We also share the mode in which you asked the question, and any messages or photos you send in that bot chat while your request is open, but not the rest of your bot conversation. Staff replies are labelled Swoovr team.";
    public const string HandoffRetention = "For bot handoffs, we delete the shared question text, and any messages or photos sent while the request was open, 90 days after the handoff is resolved or cancelled. We keep only counts, without question text, for 13 months.";
    public const string MeetupFeedback = "After an accepted meet-up, we may privately ask how it went. If you answer, we keep your meet-up feedback (your answer and any note you add), the meet-up and the other member it is about. Only our Trust & Safety team can read it, to follow up on safety and to count answers in aggregate. The other member is never told, and it never rates, ranks or automatically acts against anyone. We delete it 12 months after you give it, or with your account, unless a legal hold or safety investigation requires us to keep it longer.";
    public const string SessionFeedback = "Optional after-meeting feedback you save in a meeting-safety session appears only in your own member features and does not automatically change another person's reputation.";
    public const string Activity = "Recent activity and activity filters: if you enable \"Show my recent activity\", we keep the day of your most recent activity on Swoovr, not the time, and members who have also enabled it see a broad band on your profile, such as active in the last week. If you enable \"Include me in activity filters\", members who are included too can find you with filters such as Online now or Active in the last 7 days. These settings are separate from each other and from online status, and are off unless you turn them on. We never show your last activity time. Turning recent activity off deletes the stored day.";
    public const string Sharing = "Other members see only the profile information your settings allow in each mode, your online status and recent activity band if the conditions described above are met, and the messages you send them.";
    public const string Away = "Reminders while you're away: if you haven't used Swoovr for 30, 60, 90 or 180 days and your profile is still shown in at least one mode, we may send you a private reminder that it is still shown and that you can pause it. We use the last time your account was used to decide this. These reminders never name a mode or another member, follow your notification settings and quiet hours, and you can turn them off in Notifications. They are service reminders about your own account, not marketing. We never pause, hide or delete your profile because you've been away.";
    public const string Reverification = "ends sooner if you change a verified profile photo. We may also ask you to verify again, for example after a report about your photos or a possible impersonation. We tell you privately and give you 14 days to verify again the same way, or to appeal once. If you do neither, your Photo Verified badge ends. Nothing else about your account changes, and other members aren't told why. We keep a record of the request, any appeal and the outcome for 24 months after it closes. Other members see roughly how long ago your badge was awarded (for example, \"Verified 1 to 3 months ago\"), never the date, and Photo Verified is never a safety guarantee.";

    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Privacy notice 0.27: " + what); checks++; }
        List<string> Section(string id) => Swoovr.Client.PrivacyNotice.Sections.Single(s => s.Id == id).Paragraphs.ToList();
        bool After(string id, string sentence, string previousStart)
        {
            var paragraphs = Section(id);
            var at = paragraphs.IndexOf(sentence);
            return at >= 1 && paragraphs[at - 1].StartsWith(previousStart, StringComparison.Ordinal);
        }
        Expect(After("messages", ReportImages, "If you report a conversation"), "the report-images sentence (Q217.1 A) follows the reported-conversation sentence, word for word");
        Expect(After("messages", HandoffMode, "If you ask a Swoovr bot to pass a question to our team"), "the bot request sentence names photos (Q224.2 A), word for word");
        Expect(After("retention", HandoffRetention, "Customer support records are retained"), "the bot handoff retention sentence names photos (Q224.2 A), word for word");
        Expect(Section("meeting-safety").Count(p => p.StartsWith(SessionFeedback, StringComparison.Ordinal)) == 1, "the session feedback sentence is narrowed (Q226.2 A)");
        Expect(After("meeting-safety", MeetupFeedback, SessionFeedback), "the meet-up feedback sentence (Q226.1 A) follows it, word for word");
        Expect(After("collect", Activity, "Online status: if you enable"), "the recent activity sentence (Q227.1 A) follows online status, word for word");
        Expect(Section("sharing").Contains(Sharing), "other members see the recent activity band (Q227.2 A)");
        Expect(Section("why").LastOrDefault() == Away, "the away reminders sentence (Q228.1 A) closes \"Why we collect and use it\", word for word");
        Expect(Section("photos").Count(p => p.StartsWith("If you choose to get Photo Verified", StringComparison.Ordinal) && p.EndsWith(Reverification, StringComparison.Ordinal)) == 1,
            "the reverification sentences (Q229.1 A) close the Photo Verified paragraph, word for word");
        var all = Swoovr.Client.PrivacyNotice.Sections.SelectMany(s => s.Paragraphs).ToList();
        foreach (var sentence in new[] { ReportImages, HandoffMode, HandoffRetention, MeetupFeedback, Activity, Sharing, Away })
            Expect(all.Count(p => p == sentence) == 1, "each approved sentence appears once");
        Expect(!all.Any(p => p.StartsWith("Optional after-meeting feedback appears only", StringComparison.Ordinal))
            && !all.Any(p => p.Contains("your online status if the conditions", StringComparison.Ordinal)), "the replaced 0.26 wording is gone");
        Expect(Swoovr.Client.PrivacyNotice.Version == "0.27, 6 December 2026" && Swoovr.Client.PrivacyNotice.StatusLabel == "Privacy notice — approved 6 December 2026.", "version and status");
        Expect(!Swoovr.Client.PrivacyNotice.StatusLabel.Contains("draft", StringComparison.OrdinalIgnoreCase)
            && !all.Any(p => p.Contains("draft", StringComparison.OrdinalIgnoreCase)), "in force, never draft (D310)");
        Expect(Swoovr.Contracts.PrivacyNoticeVersion.ContentSha256 == Swoovr.Client.PrivacyNoticeText.Hash(), "PrivacyNoticeVersion.ContentSha256 must be " + Swoovr.Client.PrivacyNoticeText.Hash());
        Expect(Swoovr.Contracts.PrivacyNoticeVersion.AcknowledgementKey == "privacy-0.27", "acknowledgement key");
        var current = Swoovr.Contracts.PrivacyNoticeVersion.Current;
        DateOnly from = new(2026, 12, 6), before = new(2026, 12, 5);
        foreach (var (name, gate) in new (string, Func<string, DateOnly, bool>)[] {
            ("report images", Swoovr.Contracts.PrivacyNoticeVersion.CoversReportImages),
            ("bot request photos", Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoffPhotos),
            ("meet-up feedback", Swoovr.Contracts.PrivacyNoticeVersion.CoversMeetupFeedback),
            ("activity", Swoovr.Contracts.PrivacyNoticeVersion.CoversActivity),
            ("away reminders", Swoovr.Contracts.PrivacyNoticeVersion.CoversInactivityReminders),
            ("reverification", Swoovr.Contracts.PrivacyNoticeVersion.CoversPhotoReverification) })
            Expect(gate(current, from) && !gate(current, before) && !gate("0.26, 3 December 2026", new(2027, 1, 1)), name + " gate opens on 6 December 2026 with 0.27, never with 0.26");
        Console.WriteLine($"PASS: privacy notice 0.27 ({checks}: report images, bot request photos, meet-up feedback, recent activity, away reminders and reverification word for word; version, status, key, hash and gates).");
    }
}
