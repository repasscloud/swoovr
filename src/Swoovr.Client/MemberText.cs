using Swoovr.Contracts;
namespace Swoovr.Client;

/// <summary>
/// Wording for the member screens (Explore, person pages, Connections, the restricted screen), shared by the app and
/// the web so both say the same thing about the same API answer (D141). Words only: every rule is the API's.
/// </summary>
public static class MemberText
{
    /// <summary>
    /// A refusal that replaces a whole member screen (D127, D160, D62, D139): restricted, suspended or terminated, the
    /// age check, the beta gate or a locked account. Null when the code isn't one of them.
    /// </summary>
    public static string? Barred(string? code) => code switch
    {
        "mfa-required" => "Configure and verify MFA under your account security before continuing.",
        ProblemCodes.AccountRestricted => "Your account is restricted. You can't use Swoovr until this is lifted. Read the notice under Me to see why; you can appeal within 30 days.",
        ProblemCodes.AccountSuspended => "Your account is suspended. Read the notice under Me to see why; you can appeal within 30 days.",
        ProblemCodes.AgeVerificationRequired => "We need to confirm you're 18 or over before you can keep using Swoovr. Verify your ID under Me.",
        ProblemCodes.BetaNotEnrolled => "This opens once your email is on the private beta list.",
        ProblemCodes.AccountLocked => "This account is locked.",
        ProblemCodes.PolicyAcceptanceRequired => "Review the current approved policies under Me before continuing.",
        ProblemCodes.PhoneVerificationRequired => "Verify your mobile number under Me to keep using Swoovr.",
        ProblemCodes.AccountDeletionPending => "Your account is being deleted. You can cancel under Me → Your data and account.",
        _ => null,
    };

    /// <summary>The restricted screen's heading for an account state (D160); null when the account is active.</summary>
    public static string? RestrictedTitle(string accountState) => accountState switch
    {
        "active" => null,
        "suspended" => "Your account is suspended",
        "terminated" => "Your account has been closed",
        "locked" => "Your account is temporarily locked",
        // D325 (Q132 B): a restriction no longer takes over the app; the account page shows RestrictionNotice instead.
        "restricted" => null,
        "pendingDeletion" => "Your account is being deleted",
        _ => "Your account is restricted",
    };

    /// <summary>D148: the phone step's words, shared by the web and the app.</summary>
    public const string PhoneIntro = "We text a six-digit code to check your mobile number. Your number is never shown to other members.";

    public const string NumberCannotBeUsed = "This number cannot be used. Contact support.";

    public static string PhoneProblem(string? code) => code switch
    {
        ProblemCodes.InvalidPhone => "Enter a mobile number, for example 0412 345 678 or +61 412 345 678.",
        ProblemCodes.PhoneCodeCooldown => "Wait a minute before asking for another code.",
        ProblemCodes.PhoneCodeLimit => "Too many codes. Try again in an hour.",
        ProblemCodes.PhoneCodeWrong => "That code isn't right. Check it and try again.",
        ProblemCodes.PhoneCodeExpired => "That code has expired. Ask for a new one.",
        ProblemCodes.TooManyAttempts => "Too many wrong codes. Ask for a new one.",
        // Issue 254 (owner): one answer for a number in use or refused, never saying which (both are private).
        ProblemCodes.PhoneInUse or ProblemCodes.IdentifierRestricted => NumberCannotBeUsed,
        ProblemCodes.PhoneAlreadyVerified => "That number is already verified.",
        ProblemCodes.PhoneSendFailed => "We couldn't send a code just now. Try again.",
        _ => "That didn't work. Try again.",
    };

    /// <summary>What a connection is called in each mode (D176); the rules are the same in every mode for now.</summary>
    public static string ConnectionLabel(string modeId) => modeId switch
    {
        "dating" => "Match", "friends" => "Friend", "activities" => "Activity partner", "business" => "Contact", _ => "Connection",
    };

    /// <summary>D176: what disconnecting does, shown before the member confirms.</summary>
    public const string DisconnectExplained = "You'll no longer be connected in this mode. They aren't told, and they can't ask again here for 30 days. If no other mode connects you, your chat closes and stays readable.";

    public const string RestrictedBody = "You can't use Swoovr until this is lifted. Read the notice to see why; you can appeal within 30 days.";

    /// <summary>D170: a pending deletion says how to change your mind instead of pointing at a notice.</summary>
    public static string RestrictedBodyFor(string? accountState, string? reference = null) => accountState switch
    {
        "pendingDeletion" => "You can still change your mind: open Your data and account to cancel.",
        "locked" => LockedBody + (reference is null ? "" : " Your reference: " + reference + "."),
        _ => RestrictedBody,
    };

    /// <summary>D325 (Q132 B): what a restriction limits, in the member's words.</summary>
    public static string RestrictionNotice(IReadOnlyList<string>? limits, DateTimeOffset? until)
    {
        var names = (limits ?? []).Select(PausedFeature).OfType<string>().ToList();
        var what = names.Count switch { 0 => "some features", 1 => names[0], _ => string.Join(", ", names[..^1]) + " and " + names[^1] };
        return $"Your account is restricted{(until is { } u ? $" until {u:d MMMM yyyy}" : "")}: {what} {(names.Count == 1 ? "is" : "are")} paused. Everything else works as usual. You can appeal within 30 days.";
    }

    /// <summary>D325: a restriction's wire code (as in <c>restrictionLimits</c> and a 403's <c>limit</c>) in the member's words; null when unknown.</summary>
    private static string? PausedFeature(string? limit) => limit switch
    {
        "discovery" => "showing you in Explore", "requests" => "sending new requests", "messages" => "sending messages", "photos" => "adding photos", _ => null,
    };

    /// <summary>
    /// D495 (#197): what a <c>403 restricted</c> answer says, in the same words as <see cref="RestrictionNotice"/>: the paused
    /// feature and the end date. A missing or unknown feature, or no end date, still reads as a whole sentence.
    /// </summary>
    public static string RestrictedFeature(string? limit, DateTimeOffset? until)
    {
        var what = PausedFeature(limit) is { } name ? char.ToUpperInvariant(name[0]) + name[1..] : "This";
        return until is { } u ? $"{what} is paused until {u:d MMMM yyyy}." : $"{what} is paused while your account is restricted.";
    }

    /// <summary>D495: where a restricted member reads why and appeals, and the link's words (as on the account page).</summary>
    public const string NoticesPath = "/me/notices";
    public const string NoticesLink = "Read the notice";

    /// <summary>#190 §10 (D323): a staff sign-in lock. No internal reason is ever shown.</summary>
    public const string LockedBody = "Access to this account is paused while we look into it. Contact support at swoovr.com/support and quote your reference.";

    /// <summary>Why Explore shows no one for a mode (D125, D139, D157); null when the API answered with people.</summary>
    public static string? ExploreNotice(string? code, string modeLabel) => code switch
    {
        ProblemCodes.ModeNotEnabled => $"{modeLabel} is off for you, so you can't see who's here. Turn it on in your profile under Me.",
        ProblemCodes.ModePaused => ModePausedNotice(modeLabel), // D535
        ProblemCodes.DateOfBirthRequired => "Add your date of birth under Me to discover people. It's never shown.",
        ProblemCodes.DatingDetailsRequired => "Dating needs your gender and who you'd like to see. Set them under Me → Who I'd like to meet.",
        ProblemCodes.HomeCityRequired => "Add your home city to discover people in your community.",
        ProblemCodes.MarketNotOpen => "Swoovr isn't available in your area yet. We're expanding to new cities.",
        _ => null,
    };

    /// <summary>Why a request wasn't sent (D112, D125).</summary>
    public static string RequestProblem(string? code, RestrictedFeatureProblem? restriction = null) => code switch
    {
        // D495 (#197): only a requests restriction refuses a request, so that's the fallback when the API didn't say.
        ProblemCodes.Restricted => RestrictedFeature(restriction?.Limit ?? "requests", restriction?.Until),
        ProblemCodes.RequestPending => "There's already a request between you in this mode.",
        ProblemCodes.AlreadyConnected => "You're already connected in this mode.",
        ProblemCodes.TooManyRequests => "You've sent a lot of requests today. Try again later.",
        ProblemCodes.RecentlyDeclined => "You can't ask again in this mode yet.",
        ProblemCodes.BotCannotInitiate => "This account can't send requests.",
        ProblemCodes.ArrivalRequired => "You can send requests here once you've confirmed you've arrived.",
        ProblemCodes.RequestsUnavailable => RequestsUnavailable, // D534
        ProblemCodes.ModePaused => "You've paused this mode. Resume it under Me > Profile to send requests here.", // D535
        // D533 (issue 838): the introduction's refusals, in the API's words.
        ProblemCodes.ProfileTextContact => "Remove phone numbers, email addresses, links and handles, then try again.",
        ProblemCodes.InvalidIntroduction => $"Keep an introduction to {RequestIntroductionLimits.Max} characters and a few lines.",
        _ => "That request couldn't be sent.",
    };

    /// <summary>Why confirm-arrival didn't confirm (D149); the trip stays upcoming and the member can try again or ask support.</summary>
    public static string ArrivalProblem(string? code) => code switch
    {
        ProblemCodes.ArrivalTooEarly => "You can confirm your arrival from your arrival date.",
        ProblemCodes.LocationUnusable => "We couldn't use your location. Turn location on for Swoovr and try again, or ask Swoovr support to look.",
        ProblemCodes.LocationOutsideMarket => "Your location isn't in this trip's city yet. Try again once you're there, or ask Swoovr support to look.",
        ProblemCodes.TripNotLive => "This trip is cancelled, over, or somewhere Swoovr isn't open.",
        ProblemCodes.TooManyAttempts => "That's a lot of location checks. Try again later.",
        _ => "We couldn't confirm your arrival. Try again.",
    };

    /// <summary>A trip's arrival as its owner reads it (D149), or null before any check.</summary>
    public static string? ArrivalState(string state) => state switch
    {
        "arrived" => "Arrived: you can send requests to locals.",
        "unconfirmed" => "Arrival not confirmed yet.",
        _ => null,
    };

    public const string Arrived = "You've arrived. You can now send requests to people here.";
    public const string BrowsingBeforeArrival = "You're looking before you arrive. You can send requests once you've confirmed you've arrived.";

    /// <summary>
    /// PR 526 review (D419): an open Explore page hides its online dots this long after the list loaded, so it never keeps
    /// showing someone as online; loading the list again (which counts towards the search limit) shows them afresh.
    /// </summary>
    public static readonly TimeSpan OnlineShownFor = TimeSpan.FromMinutes(2);

    /// <summary>Issue 495 (D418): gender and orientation on one line, only what the API returned for this mode.</summary>
    public static string CardIdentity(ProfileCard card) => string.Join(" · ", new[] { card.Gender, card.Orientation }.Where(v => !string.IsNullOrWhiteSpace(v)));

    /// <summary>Issue 497: the viewer's standing with someone in the mode they're browsing. D443 (issue 589): "New member"
    /// (issue 498) is an overlay on the photo now, so this row only ever says where the two of you stand.</summary>
    public static string CardStatus(ProfileCard card) => card.Connection switch
    {
        "connected" => "Connected", "sent" => "Request sent", "received" => "Request received", _ => "",
    };

    /// <summary>
    /// D526 (Q210, #59): an "Available for…" status in the reader's own time: "Available until 9:30 pm" when it ends today,
    /// "Available until midnight" when it ends at the coming midnight, otherwise "Available until Sun 11:59 pm". Null when
    /// there is none or it has ended (a list left open past the end stops showing it on the next render).
    /// </summary>
    public static string? Available(AvailableView? available, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (available is null || available.Until <= now) return null;
        zone ??= TimeZoneInfo.Local;
        var (end, today) = (TimeZoneInfo.ConvertTime(available.Until, zone), TimeZoneInfo.ConvertTime(now, zone).Date);
        static string Clock(DateTimeOffset at) => at.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant();
        if (end.TimeOfDay == TimeSpan.Zero && end.Date == today.AddDays(1)) return "Available until midnight";
        return end.Date == today ? $"Available until {Clock(end)}"
            : $"Available until {end.ToString("ddd", System.Globalization.CultureInfo.InvariantCulture)} {Clock(end)}";
    }

    /// <summary>
    /// D348: the text for a distance band, or null when there is nothing to show (hidden, unknown or absent). A home-city
    /// band says so, because it is never a current position.
    /// </summary>
    public static string? Distance(DistanceView? distance)
    {
        var range = distance?.Band switch
        {
            "nearby" => "under 2 km",
            "within10Km" => "2–10 km",
            "km10To20" => "10–20 km",
            "km20To30" => "20–30 km",
            "km30To40" => "30–40 km",
            "km40To50" => "40–50 km",
            "over50Km" => "over 50 km",
            _ => null,
        };
        return range is null ? null : distance!.Basis switch
        {
            "homeCity" => $"Home cities {range} apart",
            "gps" => range == "under 2 km" ? "Nearby, under 2 km" : $"About {range} away",
            _ => null,
        };
    }

    /// <summary>"Check my location matches" (D349): the day's Home City outcome so far. Away is never a penalty.</summary>
    public static string HomeCheck(string outcome) => outcome switch
    {
        "consistent" => "Thanks. Your location matches your home city.",
        "inconsistent" => "Your location isn't in your home city's area. That's fine if you're away.",
        _ => "Nothing to check right now.",
    };

    /// <summary>Why Traveller Search isn't open through a trip (D142).</summary>
    public static string SearchProblem(string? code) => code switch
    {
        ProblemCodes.TripNotLive => "This trip is cancelled, over, or somewhere Swoovr isn't open.",
        ProblemCodes.SearchNotOpen => "Search opens 14 days before you arrive, while the trip is visible to locals, and never in your own city.",
        ProblemCodes.MarketNotOpen => "Swoovr doesn't offer this mode there.",
        _ => ExploreNotice(code, "This mode") ?? Barred(code) ?? "We couldn't search there. Try again later.",
    };

    /// <summary>What happened after accept, decline or withdraw; the same words on Connections and person pages.</summary>
    public static string Answered(string answer, bool ok) => !ok ? "That request isn't available any more." : answer switch
    {
        "accept" => "Connected.", "decline" => "Declined. They won't be told why.", _ => "Request withdrawn.",
    };

    public const string RequestUnavailable = "Requests open when you're in the same Swoovr market.";
    /// <summary>D534 (issue 833): the person paused new requests in this mode. Neutral: never says why.</summary>
    public const string RequestsUnavailable = "Requests aren't available in this mode right now.";
    /// <summary>D535 (issue 832): Explore, Near me, search and visitors while the member's own mode is paused.</summary>
    public static string ModePausedNotice(string modeLabel) => $"You've paused {modeLabel}. You're not shown to new people here, and you won't see new people until you resume it.";
    /// <summary>D535: the preview before pausing a mode: what changes and what doesn't. Never called incognito, suspension or deletion.</summary>
    public static IReadOnlyList<string> ModePauseChanges(string modeLabel) =>
    [
        $"You won't appear in Explore, Near me, search or visitor lists in {modeLabel}, and people who haven't connected with you can't open your {modeLabel} profile.",
        $"No one can send you a new request in {modeLabel}, and you won't see or contact new people there.",
    ];
    public static IReadOnlyList<string> ModePauseKeeps(string modeLabel) =>
    [
        $"Your {modeLabel} connections, requests you already have, and your chats carry on.",
        "Your other modes aren't affected.",
        "Nothing is deleted, and there's no end date: it stays paused until you resume it.",
    ];
    public const string ModePauseDifference = "Pausing isn't incognito, and it isn't a suspension or deleting your account. Your account stays open and only you can resume this mode.";
    public const string ModeRequestsClosedByPause = "New requests are closed while this mode is paused. This switch keeps its own setting for when you resume.";

    /// <summary>D534: the member's own switch and what it does (and doesn't) change.</summary>
    public const string PauseRequestsHelp = "People can still see your profile here. Requests you already have stay open, and your chats carry on. Anyone who tries to send one sees that requests aren't available, not why.";
    public const string BlockExplained = "You won't see each other anywhere on Swoovr, and any requests between you are cancelled. They aren't told.";
    public const string Blocked = "Blocked. You won't see each other. You can unblock from Connections.";

    /// <summary>A notice's heading for its kind (D135).</summary>
    public static string NoticeTitle(string kind) => kind switch
    {
        "warning" => "A warning on your account",
        "restriction" => "Your account is restricted",
        "suspension" => "Your account is suspended",
        "termination" => "Your account has been closed",
        "appealUpheld" => "Your appeal wasn't accepted",
        "appealOverturned" => "Your appeal was accepted",
        "contentRemoved" => "Content removed by Swoovr",
        "sanctionLifted" => "An action on your account was lifted",
        _ => "Notice",
    };

    /// <summary>What a member sees of their own report (D131): its review status.</summary>
    public static string ReportStatus(string status) => status switch { "submitted" => "Submitted", "underReview" => "Under review", "reviewed" => "Reviewed", _ => "Closed" };

    /// <summary>D190: the general outcome of a closed report, never which action.</summary>
    public static string ReportLine(MyReportView report) =>
        $"{report.CreatedAt:d MMM yyyy}{(report.Serious ? " (serious incident)" : "")}: {ReportStatus(report.Status)}" + report.Outcome switch
        {
            "actionTaken" => ". We took action on this report.",
            "noBreachFound" => ". We reviewed it and didn't find a breach of our rules.",
            _ => "",
        };

    /// <summary>
    /// D190 (policy §9): shown before the Serious Safety Incident form, on the web and in the app. Australian services
    /// only for the Adelaide beta; the app makes the numbers tap-to-call. Swoovr never contacts police for the member.
    /// </summary>
    /// <summary>#103 (D204): the country's contacts come from the API (SafetyText); this line never names a number.</summary>
    public const string ImmediateDanger = "If you're in immediate danger, contact your local emergency services now.";
    public const string SeriousPromise = "We'll preserve what's on Swoovr about this, review it urgently, and won't tell the other person you reported them. We don't contact police for you, but we will help police if they ask.";

    public static string PoliceAnswer(string answer) => answer switch
    {
        "contacted" => "I've contacted police",
        "will-contact" => "I want to contact police",
        _ => "Not now",
    };

    /// <summary>D190: how someone the member dealt with stands now.</summary>
    public static string SafetyState(string state) => state switch
    {
        "connected" => "Connected", "pending" => "Request pending", "blocked" => "Blocked", "disconnected" => "Disconnected",
        "declined" => "Declined", "deleted" => "Account deleted", _ => "No longer connected",
    };

    /// <summary>Whether a notice's action may still be appealed from it (D135).</summary>
    public static bool Appealable(NoticeView notice) => notice.Sanction is { CanAppeal: true, AppealStatus: null } && notice.Kind is not ("appealUpheld" or "appealOverturned" or "sanctionLifted");

    public static string AppealStatus(string status) => status == "pending" ? "being reviewed" : status == "overturned" ? "accepted" : "not accepted";

    /// <summary>The ID check's state as the member reads it (D126).</summary>
    public static string VerificationState(IdVerificationView view) => (view.IdStatus, view.AttemptState) switch
    {
        ("verified", _) => $"Your ID is verified{(view.CheckedAt is { } at ? $" (checked {at:d MMM yyyy})" : "")}.",
        (_, "created") => "Your check is ready. Continue on Didit to start it.",
        (_, "inProgress") => "Your check is in progress on Didit.",
        (_, "inReview") => "Didit is reviewing your check. This can take a little while.",
        ("rejected", _) => "Your ID couldn't be verified.",
        (_, "expired" or "abandoned") => "Your last check wasn't finished.",
        _ => "You haven't verified your ID.",
    };

    /// <summary>Why a check couldn't start.</summary>
    public static string VerificationProblem(string? code) => code switch
    {
        ProblemCodes.VerificationAttemptUsed => "You've used your ID check. Contact Swoovr support if you'd like another.",
        ProblemCodes.AlreadyVerified => "Your ID is already verified.",
        ProblemCodes.VerificationProviderFailed => "We couldn't start the ID check. Try again shortly.",
        _ => "ID verification isn't available right now.",
    };
}
