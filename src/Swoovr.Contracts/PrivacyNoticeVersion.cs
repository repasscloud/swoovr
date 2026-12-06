using System.Globalization;

namespace Swoovr.Contracts;

/// <summary>The privacy notice in force (text: Swoovr.Client.PrivacyNotice), where hosts can check it too.</summary>
public static class PrivacyNoticeVersion
{
    public const string Current = "0.26, 3 December 2026";

    /// <summary>D474 (#663): the SHA-256 of the notice text in force (Swoovr.Client.PrivacyNotice sections, see
    /// PrivacyNoticeText.Hash). Members acknowledge exactly this text; Swoovr.Checks holds the two together.</summary>
    public const string ContentSha256 = "1086d9239b2fd8a6c976a4d036ce1fad8483b9191f4a54def8d33d6081ddf707";

    /// <summary>D474: the policy_acceptances version a member's acknowledgement of this notice is recorded under
    /// ("privacy-0.26"). It is kept apart from the terms and guidelines versions, which never start with "privacy-".</summary>
    public static string AcknowledgementKey => "privacy-" + Current.Split(',', 2)[0].Trim();

    /// <summary>Issue 488 (D413): staff may view members' ID documents only once notice 0.21 or later is in force.</summary>
    public static bool CoversIdReview(string version, DateOnly today) => InForce(version, today, new Version(0, 21));

    /// <summary>D427 (#530): Photo Verified (the photo holding the code) reaches members only once notice 0.22 or later is in force.</summary>
    public static bool CoversPhotoVerification(string version, DateOnly today) => InForce(version, today, new Version(0, 22));

    /// <summary>D473/D474 (#663): restricted profile details (identity and background, income) only once notice 0.23 or later is in force.</summary>
    public static bool CoversRestrictedDetails(string version, DateOnly today) => InForce(version, today, new Version(0, 23));

    /// <summary>D485 (Q203, #705): staff may view the name from a member's ID check in a name-only review once notice 0.24 or later is in force.</summary>
    public static bool CoversNameReview(string version, DateOnly today) => InForce(version, today, new Version(0, 24));

    /// <summary>D512 (Q214 A, #775): a bot handoff (staff see a question a member chose to share) only once notice 0.25 or later is in force.</summary>
    public static bool CoversBotHandoff(string version, DateOnly today) => InForce(version, today, new Version(0, 25));

    /// <summary>Q212 (D517, #758): the notice revision that must add the report-images sentence. 0.25 (bot handoff) and 0.26
    /// (D540: voice, bot request conversations, request introductions, social links) came first without it, because its
    /// wording (Q217, #851) is still open, so it is 0.27. PrivacyNoticeChecks fails if the notice reaches this version without it.</summary>
    public static readonly Version ReportImagesFrom = new(0, 27);

    /// <summary>Q212 (D517, #758): images attached to a report only once the notice that mentions them is in force.</summary>
    public static bool CoversReportImages(string version, DateOnly today) => InForce(version, today, ReportImagesFrom);

    /// <summary>Q219 (D525, #449): the notice revision that adds the voice-introduction sentence (Q219.1 A, owner
    /// 3 December 2026: 0.26, in force from 3 December 2026, D540). PrivacyNoticeChecks fails if the notice reaches this version without it.</summary>
    public static readonly Version VoiceIntroductionsFrom = new(0, 26);

    /// <summary>Q219 (D525): voice introductions only once the notice that mentions them is in force.</summary>
    public static bool CoversVoiceIntroductions(string version, DateOnly today) => InForce(version, today, VoiceIntroductionsFrom);

    /// <summary>Q220 (D527, #860): the notice revision that says messages a member sends while a bot request is open also
    /// go to the team (Q220.2 A, owner 3 December 2026: 0.26, in force from 3 December 2026, D540). PrivacyNoticeChecks fails if the notice reaches this version without it.</summary>
    public static readonly Version BotHandoffConversationFrom = new(0, 26);

    /// <summary>Q220 (D527, #860): a bot request as a conversation (follow-ups shared with staff) only once the notice that says so is in force.</summary>
    public static bool CoversBotHandoffConversation(string version, DateOnly today) => InForce(version, today, BotHandoffConversationFrom);

    /// <summary>Issue 818 (D539, Q222.1 A CONFIRMED 3 December 2026): the notice revision that must describe social links and websites
    /// on profiles: 0.26, in force from 3 December 2026 (D540); PrivacyNoticeChecks fails if the notice reaches it without them.</summary>
    public static readonly Version SocialLinksFrom = new(0, 26);

    /// <summary>Issue 818 (D539): members' social links and websites only once the notice that describes them is in force.</summary>
    public static bool CoversSocialLinks(string version, DateOnly today) => InForce(version, today, SocialLinksFrom);

    /// <summary>Q226 (D543, issue 839): the notice revision that must say Trust &amp; Safety can read private post-meet-up feedback.
    /// Notice 0.26 says after-meeting feedback "appears only in your own member features", so it is 0.27, where Q217 already
    /// points. PrivacyNoticeChecks fails if the notice reaches this version without the sentence.</summary>
    public static readonly Version MeetupFeedbackFrom = new(0, 27);

    /// <summary>Q226 (D543): post-meet-up safety feedback only once the notice that describes it is in force.</summary>
    public static bool CoversMeetupFeedback(string version, DateOnly today) => InForce(version, today, MeetupFeedbackFrom);

    /// <summary>Q227 (D544, issue 830): the notice revision that must describe recent-activity bands and activity filters. Notice
    /// 0.26 describes online status only ("We do not disclose your last activity time to other members"), so it is 0.27, where
    /// Q217 already points. PrivacyNoticeChecks fails if the notice reaches this version without the sentence.</summary>
    public static readonly Version ActivityFrom = new(0, 27);

    /// <summary>Q227 (D544): recent activity and activity filters only once the notice that describes them is in force.</summary>
    public static bool CoversActivity(string version, DateOnly today) => InForce(version, today, ActivityFrom);

    /// <summary>Q228 (D545, issue 831): the notice revision that must describe reminders sent while a member is away (inactivity
    /// reminders). Notice 0.26 says activity is processed for online status only when that is on, and that Swoovr sends no direct
    /// marketing, so it is 0.27, with Q217, Q226 and Q227. PrivacyNoticeChecks fails if the notice reaches it without the sentence.</summary>
    public static readonly Version InactivityRemindersFrom = new(0, 27);

    /// <summary>Q228 (D545): inactivity reminders only once the notice that describes them is in force.</summary>
    public static bool CoversInactivityReminders(string version, DateOnly today) => InForce(version, today, InactivityRemindersFrom);

    /// <summary>Q229 (D546, issue 836): the notice revision that must say Swoovr may ask a member to verify their photos again and
    /// that the badge ends if they don't. Notice 0.26 says Photo Verified "lasts 12 months, and ends sooner if you change a
    /// verified profile photo", so it is 0.27, with Q217 and Q226–Q228. PrivacyNoticeChecks fails if the notice reaches it without the sentence.</summary>
    public static readonly Version PhotoReverificationFrom = new(0, 27);

    /// <summary>Q229 (D546): staff-requested Photo Verified reverification only once the notice that describes it is in force.</summary>
    public static bool CoversPhotoReverification(string version, DateOnly today) => InForce(version, today, PhotoReverificationFrom);

    private static bool InForce(string version, DateOnly today, Version minimum)
    {
        var parts = version.Split(',', 2, StringSplitOptions.TrimEntries);
        return parts.Length == 2 && Version.TryParse(parts[0], out var number) && number >= minimum
            && DateOnly.TryParseExact(parts[1], "d MMMM yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) && from <= today;
    }
}
