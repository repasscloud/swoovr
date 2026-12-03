/// <summary>
/// Privacy Notice 0.26 (D540), effective 3 December 2026: the owner's answers Q219.1 A (voice introductions, #449), Q220.1 A
/// (a bot request as a conversation with the team, #860; legal approved on #865), Q221.1 A (introductions sent with connection
/// requests, #838) and Q222.1 A (social links and websites, #818) appear word for word, each where it belongs. The report-images
/// sentence (Q217, #851) is not in 0.26, so that gate waits for 0.27. Version, status, acknowledgement key, hash and the three
/// production gates (voice, bot request conversation, social links) match.
/// </summary>
static class PrivacyNotice026Checks
{
    public const string Voice = "If you add a voice introduction, we check it for malware, our team listens to it before anyone else can hear it, we play it only in the modes you choose, and we keep and delete it like your photos.";
    public const string HandoffMode = "We also share the mode in which you asked the question, and any messages you send in that bot chat while your request is open, but not the rest of your bot conversation. Staff replies are labelled Swoovr team.";
    public const string HandoffRetention = "For bot handoffs, we delete the shared question text, and any messages sent while the request was open, 90 days after the handoff is resolved or cancelled. We keep only counts, without question text, for 13 months.";
    public const string Inspection = "inspect newly submitted profile about text, text messages and introductions sent with connection requests for limited";
    public const string Removal = "Authorised staff can remove an individual profile-text field, a reported text message or a reported request introduction.";
    public const string SocialLinks = "If you add social profiles or websites to your profile, we keep the link, the modes you show it in and who can see it there, and our staff's review decisions. Our staff open each link to check it before it shows. Anyone who can see a link can open it, and the other site may show more about you than Swoovr does. A link isn't proof that the account is yours.";

    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Privacy notice 0.26: " + what); checks++; }
        List<string> Section(string id) => Swoovr.Client.PrivacyNotice.Sections.Single(s => s.Id == id).Paragraphs.ToList();
        bool After(string id, string sentence, string previousStart)
        {
            var paragraphs = Section(id);
            var at = paragraphs.IndexOf(sentence);
            return at >= 1 && paragraphs[at - 1].StartsWith(previousStart, StringComparison.Ordinal);
        }
        Expect(After("photos", Voice, "If you choose to get Photo Verified"), "the voice sentence (Q219.1 A) closes \"Your photos\", word for word");
        Expect(After("messages", HandoffMode, "If you ask a Swoovr bot to pass a question to our team"), "the bot request sentence (Q220.1 A) follows the handoff sentence, word for word");
        Expect(After("retention", HandoffRetention, "Customer support records are retained"), "the bot handoff retention sentence (Q220.1 A) follows the support records paragraph, word for word");
        Expect(Section("text-review").Count(p => p.Contains(Inspection, StringComparison.Ordinal)) == 1, "automated inspection names request introductions (Q221.1 A)");
        Expect(Section("moderated-content").Count(p => p.StartsWith(Removal, StringComparison.Ordinal)) == 1, "staff can remove a reported request introduction (Q221.1 A)");
        Expect(After("modes", SocialLinks, "We enforce these permissions on our servers"), "the social links sentence (Q222.1 A) closes \"Your modes and who sees what\", word for word");
        var all = Swoovr.Client.PrivacyNotice.Sections.SelectMany(s => s.Paragraphs).ToList();
        foreach (var sentence in new[] { Voice, HandoffMode, HandoffRetention, SocialLinks })
            Expect(all.Count(p => p == sentence) == 1, "each approved sentence appears once");
        Expect(!all.Any(p => p.Contains("attach", StringComparison.OrdinalIgnoreCase) && p.Contains("image", StringComparison.OrdinalIgnoreCase)
            && p.Contains("report", StringComparison.OrdinalIgnoreCase)), "no report-images sentence yet (Q217 is open; 0.27)");
        Expect(Swoovr.Client.PrivacyNotice.Version == "0.26, 3 December 2026" && Swoovr.Client.PrivacyNotice.StatusLabel == "Privacy notice — approved 3 December 2026.", "version and status");
        Expect(!Swoovr.Client.PrivacyNotice.StatusLabel.Contains("draft", StringComparison.OrdinalIgnoreCase)
            && !all.Any(p => p.Contains("draft", StringComparison.OrdinalIgnoreCase)), "in force, never draft (D310)");
        Expect(Swoovr.Contracts.PrivacyNoticeVersion.ContentSha256 == Swoovr.Client.PrivacyNoticeText.Hash(), "PrivacyNoticeVersion.ContentSha256 must be " + Swoovr.Client.PrivacyNoticeText.Hash());
        Expect(Swoovr.Contracts.PrivacyNoticeVersion.AcknowledgementKey == "privacy-0.26", "acknowledgement key");
        var current = Swoovr.Contracts.PrivacyNoticeVersion.Current;
        Expect(Swoovr.Contracts.PrivacyNoticeVersion.VoiceIntroductionsFrom == new Version(0, 26) && Swoovr.Contracts.PrivacyNoticeVersion.BotHandoffConversationFrom == new Version(0, 26)
            && Swoovr.Contracts.PrivacyNoticeVersion.SocialLinksFrom == new Version(0, 26) && Swoovr.Contracts.PrivacyNoticeVersion.ReportImagesFrom == new Version(0, 27), "gate revisions: three at 0.26, report images at 0.27");
        Expect(Swoovr.Contracts.PrivacyNoticeVersion.CoversVoiceIntroductions(current, new(2026, 12, 3)) && !Swoovr.Contracts.PrivacyNoticeVersion.CoversVoiceIntroductions(current, new(2026, 12, 2)), "voice gate opens on 3 December 2026");
        Expect(Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoffConversation(current, new(2026, 12, 3)) && !Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoffConversation(current, new(2026, 12, 2)), "bot request conversation gate opens on 3 December 2026");
        Expect(Swoovr.Contracts.PrivacyNoticeVersion.CoversSocialLinks(current, new(2026, 12, 3)) && !Swoovr.Contracts.PrivacyNoticeVersion.CoversSocialLinks(current, new(2026, 12, 2)), "social links gate opens on 3 December 2026");
        Expect(!Swoovr.Contracts.PrivacyNoticeVersion.CoversReportImages(current, new(2027, 1, 1)), "report images stay closed under 0.26");
        Console.WriteLine($"PASS: privacy notice 0.26 ({checks}: voice, bot request conversation, request introductions and social links word for word; version, status, key, hash and gates).");
    }
}
