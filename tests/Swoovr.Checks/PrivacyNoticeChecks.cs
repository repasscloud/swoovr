using Swoovr.Client;

/// <summary>
/// The approved privacy notice (#99, #22; D288/D290/D310): it carries its approval label and covers every disclosure the owner asked for — the identity
/// record and what's never kept, ban matching, 2 years after termination, contact history, unsent-message retention,
/// evidence holds and the founder token — with numbers that match the decisions they describe.
/// </summary>
static class PrivacyNoticeChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Privacy notice check failed: " + what); checks++; }
        string Text(string id) => string.Join(" ", PrivacyNotice.Sections.Single(s => s.Id == id).Paragraphs);
        var all = string.Join(" ", PrivacyNotice.Sections.SelectMany(s => s.Paragraphs));

        Expect(!PrivacyNotice.StatusLabel.Contains("draft", StringComparison.OrdinalIgnoreCase) && PrivacyNotice.StatusLabel.Contains("approved 6 December 2026") && PrivacyNotice.Version == "0.27, 6 December 2026", "0.27 effective 6 December 2026 (D553), never draft");
        // Issue 208 / D333–D334: helpdesk collection, self-hosted Zammad, support retention, customer retirement, logs and backups.
        Expect(Text("collect").Contains("Customer support: when you contact us") && Text("collect").Contains("internal case notes"), "support information collected (issue 208 §2)");
        Expect(Text("sharing").Contains("self-hosted customer support system using Zammad") && Text("sharing").Contains("not an independent recipient") && Text("sharing").Contains("email service provider"), "self-hosted Zammad, not a recipient (issue 208 §3)");
        Expect(Text("retention").Contains("General Support tickets, including guest and email-only enquiries, are normally retained for up to 24 months after final closure")
            && Text("retention").Contains("at least 7 years where legally required") && Text("retention").Contains("up to 5 years after closure, legal and law-enforcement cases for up to 7 years")
            && Text("retention").Contains("privacy requests for up to 3 years") && Text("retention").Contains("security incidents for up to 5 years"), "approved helpdesk retention periods (D333)");
        Expect(!all.Contains("30-day General Support") && !Text("retention").Contains("serious-incident schedule uses 24 months"), "no withdrawn 30-day purge, no 24-month serious-incident period");
        Expect(Text("retention").Contains("retire your associated customer support account") && Text("retention").Contains("retired identifier") && !Text("retention").Contains("anonymous"), "customer retirement after final deletion, never called anonymous (issue 208 §5)");
        Expect(Text("retention").Contains("no more than 35 days") && Text("retention").Contains("daily 30-day, weekly 4-week and monthly 12-month") && Text("retention").Contains("up to 90 days"), "helpdesk backups distinguished, logs 90 days (issue 208 §6, §8)");
        Expect(Text("retention").Contains("Trust & Safety cases, including serious incidents, normally follow a five-year retention schedule"), "serious incidents follow the five-year Trust & Safety schedule (issue 208 §7)");
        // Issue 186 (Q130 A): the persistent Safety & Support country is disclosed with its limits.
        var device = string.Join(" ", PrivacyNotice.Sections.Single(s => s.Id == "device").Paragraphs);
        Expect(device.Contains("up to 12 months") && device.Contains("not used to determine your physical location") && device.Contains("personalise advertising") && device.Contains("change your country selection"), "country preference disclosed with its limits");
        Expect(string.Join(" ", PrivacyNotice.Sections.Single(s => s.Id == "collect").Paragraphs).Contains("manually selected Safety & Support country"), "country preference listed under what we collect");
        Expect(PrivacyNotice.Sections.Select(s => s.Id).Distinct().Count() == PrivacyNotice.Sections.Count, "unique section ids");
        Expect(Text("identity").Contains("legal first and last name") && Text("identity").Contains("issuing country") && Text("identity").Contains("expiry date"), "the identity record's fields (D191)");
        Expect(Text("identity").Contains("never keep your document number, address, document images, selfie, liveness or biometric data"), "what's never kept");
        Expect(Text("identity").Contains("30 days"), "Didit's 30 days (D186)");
        Expect(Text("bans").Contains("2 years") && Text("bans").Contains("does not prove who owns") && Text("bans").Contains("identity match alone does not automatically block"), "identity review remains distinct from contact blocking (D191, D217)");
        Expect(Text("bans").Contains("active, unexpired") && Text("bans").Contains("independently of the original account ban") && Text("bans").Contains("subject to legal review"), "restricted contact blocking, correction and legal gate (D217)");
        Expect(Text("contact-history").Contains("2 years") && Text("contact-history").Contains("never the new one"), "contact history (D187, #87)");
        Expect(Text("messages").Contains("30 days"), "unsent messages kept 30 days (D167)");
        Expect(Text("holds").Contains("legal hold") && Text("holds").Contains("even if you delete your account"), "evidence holds (D189, D195)");
        Expect(Text("founders").Contains("founder recovery token") && Text("founders").Contains("Also delete my founder recovery token"), "the founder token (D173, #22)");
        // D231's review exceptions as reworded by issue 208 §7 (owner text): 12 months minimum, holds extend, reassess before disposal.
        Expect(Text("retention").Contains("12 months") && Text("retention").Contains("24 months")
            && Text("retention").Contains("applicable legal holds may extend retention") && Text("retention").Contains("records are reassessed"), "review retention exceptions and hold extension (D231, issue 208)");
        Expect(Text("moderation-reporting").Contains("36 months") && Text("moderation-reporting").Contains("not verified residence"), "reporting receipt purpose and independent retention (D268)");
        Expect(Text("retention").Contains("30 days") && Text("retention").Contains("2 years"), "deletion and retention (D170)");
        Expect(Text("modes").Contains("Show my main about") && Text("modes").Contains("never your exact location"), "mode consent and distance bands (D199)");
        Expect(Text("choices").Contains("oaic.gov.au") && all.Contains(PrivacyNotice.Contact), "complaints and the contact (Q80)");
        Expect(PrivacyNotice.Contact == "privacy@swoovr.com" && !all.Contains("privacy@swoovr.app"), "the confirmed contact (D202)");
        Expect(!all.Contains("24/7"), "no round-the-clock promise");
        // D203: photos — private until checked, EXIF removed, fingerprint-only known-content matching, deletion unless held.
        // Issue 296 rewording keeps every D203 disclosure: private while checked, EXIF removed, fingerprint-only, deletion unless held.
        Expect(Text("photos").Contains("kept private while they are checked") && Text("photos").Contains("EXIF") && Text("photos").Contains("fingerprint")
            && Text("photos").Contains("unless a safety or legal retention requirement applies") && Text("photos").Contains("Didit holds them"), "the photos section (D203; #513 wording)");

        // APP 1.4 contents, APP 3.3 sensitive-information consent and APP 1.7–1.9 automated decisions (from 10 December 2026).
        Expect(Text("why").Contains("don't sell") && Text("why").Contains("required"), "purposes and the consequences of not providing information (APP 1.4(c), APP 5.2(f))");
        Expect(Text("sensitive").Contains("sexual orientation") && Text("sensitive").Contains("consent"), "sensitive information collected with consent (APP 3.3, D138)");
        Expect(Text("automated").Contains("under 18") && Text("automated").Contains("safety registry") && Text("automated").Contains("A person, not a program"), "automated decisions disclosed (APP 1.7)");
        Expect(Text("overseas").Contains("United States") && Text("overseas").Contains("Canada"), "likely overseas recipients and countries (APP 1.4(f)–(g))");
        Expect(Text("overseas").Contains("Sydney, Australia") && Text("overseas").Contains("not processed in those regions") && Text("overseas").Contains("European Union"), "Sydney processing with storage-only regional replicas");
        Expect(Text("who").Contains("ABN 74 642 243 801") && Text("international").Contains("directly to us in Australia") && Text("international").Contains("standard contractual clauses") && Text("international").Contains("California"), "operator particulars and GDPR/CCPA rights");
        Expect(Text("international").Contains("45 days") && Text("international").Contains("We do not sell personal information") && Text("international").Contains("appeal")
            && Text("international").Contains("Biometric Information Privacy Act"), "CCPA disclosures, US state appeals and biometric retention policy");
        Expect(Text("choices").Contains("access") && Text("choices").Contains("correct") && Text("choices").Contains("30 days"), "access, correction and complaint handling (APP 1.4(d)–(e))");
        Expect(Text("sharing").Contains("Didit") && Text("sharing").Contains("Twilio") && Text("sharing").Contains("Postmark (email)") && !Text("sharing").Contains("MailerSend"), "service providers named (Postmark for email, D377)");
        // Issue 296 (Q172, D374): raw originals are held privately and deleted within 30 days of the initial upload; the clock never
        // restarts; holds and appeals suspend deletion only for what they cover; no claim that originals are never kept.
        Expect(Text("photos").Contains("temporarily hold the original uploaded file in restricted private storage")
            && Text("photos").Contains("no later than 30 days after its initial upload")
            && Text("photos").Contains("does not restart after scanning, processing, retries or review")
            && Text("photos").Contains("Original files are not published to other members")
            && Text("photos").Contains("receives only a digital fingerprint of the photo, not the photo itself")
            && Text("photos").Contains("never go through this process; Didit holds them"), "raw-original photo handling (issue 296)");
        Expect(Text("retention").Contains("Raw original uploaded photos are ordinarily deleted within 30 days of the initial upload")
            && Text("holds").Contains("suspends ordinary deletion only for the information it covers"), "30-day raw-original retention and hold scope (D374)");
        Expect(!all.Contains("never the original", StringComparison.OrdinalIgnoreCase) && !all.Contains("re-made copy", StringComparison.OrdinalIgnoreCase),
            "no contradictory claim that originals are never kept (issue 296)");
        // Q212 (D517, #758): report images reach production only with the revision that mentions them (0.27: Q217 is still open, so
        // 0.26 (D540) went ahead without the sentence). If the notice
        // reaches that revision, it must carry a sentence about images attached to a report, or the gate would open on a
        // notice that never mentions them.
        Expect(!Swoovr.Contracts.PrivacyNoticeVersion.CoversReportImages("0.25, 2 December 2026", new(2027, 1, 1))
            && !Swoovr.Contracts.PrivacyNoticeVersion.CoversReportImages("0.26, 3 December 2026", new(2027, 1, 1))
            && !Swoovr.Contracts.PrivacyNoticeVersion.CoversReportImages("0.27, 10 January 2027", new(2027, 1, 9))
            && Swoovr.Contracts.PrivacyNoticeVersion.CoversReportImages("0.27, 10 January 2027", new(2027, 1, 10)), "report images wait for notice 0.27 in force (D517, Q217)");
        var current = Version.Parse(Swoovr.Contracts.PrivacyNoticeVersion.Current.Split(',', 2)[0].Trim());
        Expect(current < Swoovr.Contracts.PrivacyNoticeVersion.ReportImagesFrom
            || Swoovr.Client.PrivacyNotice.Sections.SelectMany(s => s.Paragraphs).Any(p => p.Contains("attach", StringComparison.OrdinalIgnoreCase)
                && p.Contains("image", StringComparison.OrdinalIgnoreCase) && p.Contains("report", StringComparison.OrdinalIgnoreCase)),
            "the revision that opens report images (D517) must mention images attached to a report");
        // Q219 (D525, #449): voice introductions reach production only with a revision that mentions them (0.26, in force from 3 December 2026, D540).
        Expect(!Swoovr.Contracts.PrivacyNoticeVersion.CoversVoiceIntroductions("0.25, 2 December 2026", new(2027, 1, 1))
            && !Swoovr.Contracts.PrivacyNoticeVersion.CoversVoiceIntroductions("0.26, 10 January 2027", new(2027, 1, 9))
            && Swoovr.Contracts.PrivacyNoticeVersion.CoversVoiceIntroductions("0.26, 10 January 2027", new(2027, 1, 10)), "voice introductions wait for notice 0.26 in force (D525)");
        Expect(current < Swoovr.Contracts.PrivacyNoticeVersion.VoiceIntroductionsFrom
            || Swoovr.Client.PrivacyNotice.Sections.SelectMany(s => s.Paragraphs).Any(p => p.Contains("voice", StringComparison.OrdinalIgnoreCase)),
            "the revision that opens voice introductions (D525, Q219) must mention them");
        Expect(current < Swoovr.Contracts.PrivacyNoticeVersion.VoiceIntroductionsFrom || Text("photos").Contains(PrivacyNotice026Checks.Voice),
            "the approved voice sentence (Q219.1 A, D540) is in \"Your photos\" word for word");
        // Q220 (D527, #860): follow-up messages in an open bot request reach staff only with the revision that says so. If the
        // notice reaches that revision, it must say that messages sent while the request is open are shared too; otherwise move
        // BotHandoffConversationFrom on to the revision that will.
        Expect(!Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoffConversation("0.25, 2 December 2026", new(2027, 1, 1))
            && Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoffConversation("0.26, 10 January 2027", new(2027, 1, 10)), "a bot request as a conversation waits for its notice (D527)");
        Expect(current < Swoovr.Contracts.PrivacyNoticeVersion.BotHandoffConversationFrom
            || Swoovr.Client.PrivacyNotice.Sections.SelectMany(s => s.Paragraphs).Any(p => p.Contains("bot", StringComparison.OrdinalIgnoreCase)
                && p.Contains("request is open", StringComparison.OrdinalIgnoreCase)),
            "the revision that opens bot request conversations (D527) must say messages sent while the request is open are shared");
        Expect(current < Swoovr.Contracts.PrivacyNoticeVersion.BotHandoffConversationFrom
            || (current < Swoovr.Contracts.PrivacyNoticeVersion.BotHandoffPhotosFrom
                ? Text("messages").Contains(PrivacyNotice026Checks.HandoffMode) && Text("retention").Contains(PrivacyNotice026Checks.HandoffRetention)
                : Text("messages").Contains(PrivacyNotice027Checks.HandoffMode) && Text("retention").Contains(PrivacyNotice027Checks.HandoffRetention)),
            "the approved bot request sentences (Q220.1 A, D540; photos from 0.27, Q224.2 A, D553) are in \"messages\" and \"retention\" word for word");
        // Q221 (D533, #838): from 0.26 the inspection and removal paragraphs name introductions sent with connection requests.
        Expect(current < new Version(0, 26) || Text("text-review").Contains(PrivacyNotice026Checks.Inspection) && Text("moderated-content").Contains(PrivacyNotice026Checks.Removal),
            "the approved request introduction wording (Q221.1 A, D540) is in \"text-review\" and \"moderated-content\"");
        // Issue 818 (D539, Q222): the revision that opens social links must say what is collected and shown.
        Expect(current < Swoovr.Contracts.PrivacyNoticeVersion.SocialLinksFrom
            || Swoovr.Client.PrivacyNotice.Sections.SelectMany(s => s.Paragraphs).Any(p => p.Contains("social", StringComparison.OrdinalIgnoreCase)
                && p.Contains("website", StringComparison.OrdinalIgnoreCase) && p.Contains("link", StringComparison.OrdinalIgnoreCase)),
            "the revision that opens social links (D539) must describe social links and websites");
        Expect(current < Swoovr.Contracts.PrivacyNoticeVersion.SocialLinksFrom || Text("modes").Contains(PrivacyNotice026Checks.SocialLinks),
            "the approved social links sentence (Q222.1 A, D540) is in \"Your modes and who sees what\" word for word");
        // Q226 (D543, issue 839): from the revision that opens post-meet-up feedback, the notice must say Trust & Safety can read it;
        // otherwise move MeetupFeedbackFrom on to the revision that will.
        Expect(current < Swoovr.Contracts.PrivacyNoticeVersion.MeetupFeedbackFrom
            || Swoovr.Client.PrivacyNotice.Sections.SelectMany(s => s.Paragraphs).Any(p => p.Contains("meet-up", StringComparison.OrdinalIgnoreCase)
                && p.Contains("feedback", StringComparison.OrdinalIgnoreCase) && p.Contains("Trust & Safety", StringComparison.OrdinalIgnoreCase)),
            "the revision that opens meet-up feedback (D543, Q226) must say Trust & Safety can read it");
        // Q227 (D544, issue 830): from the revision that opens recent activity and activity filters, the notice must describe
        // both; otherwise move ActivityFrom on to the revision that will.
        Expect(current < Swoovr.Contracts.PrivacyNoticeVersion.ActivityFrom
            || Swoovr.Client.PrivacyNotice.Sections.SelectMany(s => s.Paragraphs).Any(p => p.Contains("recent activity", StringComparison.OrdinalIgnoreCase)
                && p.Contains("activity filters", StringComparison.OrdinalIgnoreCase)),
            "the revision that opens recent activity and activity filters (D544, Q227) must describe them");
        // Q228 (D545, issue 831): from the revision that opens inactivity reminders, the notice must describe them and say the
        // member can pause; otherwise move InactivityRemindersFrom on to the revision that will.
        Expect(current < Swoovr.Contracts.PrivacyNoticeVersion.InactivityRemindersFrom
            || Swoovr.Client.PrivacyNotice.Sections.SelectMany(s => s.Paragraphs).Any(p => p.Contains("haven't used Swoovr", StringComparison.OrdinalIgnoreCase)
                && p.Contains("reminder", StringComparison.OrdinalIgnoreCase) && p.Contains("pause", StringComparison.OrdinalIgnoreCase)),
            "the revision that opens inactivity reminders (D545, Q228) must describe them");
        // Q229 (D546, issue 836): from the revision that opens Photo Verified reverification, the notice must say Swoovr may ask a
        // member to verify again and that the badge ends if they don't; otherwise move PhotoReverificationFrom on.
        Expect(current < Swoovr.Contracts.PrivacyNoticeVersion.PhotoReverificationFrom
            || Text("photos").Contains("Photo Verified") && Swoovr.Client.PrivacyNotice.Sections.SelectMany(s => s.Paragraphs).Any(p => p.Contains("verify again", StringComparison.OrdinalIgnoreCase)
                && p.Contains("Photo Verified", StringComparison.Ordinal) && p.Contains("appeal", StringComparison.OrdinalIgnoreCase)),
            "the revision that opens Photo Verified reverification (D546, Q229) must describe it");
        // Q224 (D527, issue 893): from the revision that opens member photos in a bot request, the notice must say photos sent
        // while the request is open are shared and deleted with it; otherwise move BotHandoffPhotosFrom on.
        Expect(current < Swoovr.Contracts.PrivacyNoticeVersion.BotHandoffPhotosFrom
            || Text("messages").Contains(PrivacyNotice027Checks.HandoffMode) && Text("retention").Contains(PrivacyNotice027Checks.HandoffRetention),
            "the revision that opens bot request photos (Q224.2 A, D553) must name photos in \"messages\" and \"retention\"");
        Console.WriteLine($"PASS: approved privacy notice 0.27 ({checks}).");
    }
}
