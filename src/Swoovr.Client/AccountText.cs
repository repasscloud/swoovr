using Swoovr.Contracts;
namespace Swoovr.Client;

/// <summary>
/// Wording for the signed-in account screen, shared by the web page (Web.Client) and any future app so every client
/// says the same thing about the same API answer. Labels only: the API decides badges, beta and access (D55).
/// </summary>
public static class AccountText
{
    // Issue 439: the date of birth follow-up after an ID check, in plain words. Neither date is ever shown (D166).
    public const string DobReviewTitle = "Your ID is verified.";
    public const string DobReview = "Someone from Swoovr will check that the date of birth on your account matches your ID. You don't need to do anything, and we'll contact you if we need more.";
    // Issue 488 (Q187): approved by the owner, 25 November 2026.
    public const string DobUnlocked = "You can now update your date of birth in Account settings.";
    public const string DobLockedCorrection = "Use the prompt above to set your date of birth to the one on your ID.";
    public const string DobLockedReview = "Swoovr is checking this against your ID, so you can't change it for now.";
    public static string DobCorrected(bool matches) => matches
        ? "Thanks. Your date of birth now matches your ID."
        : "Thanks. Someone from Swoovr will check it against your ID. Your ID Verified badge stays.";
    public const string BetaUrl = "https://swoovr.com/beta/";
    public const string EmailChangeHeading = "Your email change needs attention";
    public const string EmailChangeHelp = "Your previously accepted email remains on this account. Your account standing and existing access stay the same. Contact Support for help, or sign in again after correcting the email on your sign-in account.";
    public static string EmailChangeMessage(string code) => code switch
    {
        ProblemCodes.IdentifierRestricted => "This email address cannot currently be used with Swoovr. If you believe this is incorrect, please contact Swoovr Support for assistance.",
        ProblemCodes.TooManyRequests => "We haven't changed your Swoovr email. Too many identifier checks were made; try again in an hour.",
        "email-session-refresh-required" => "Sign in again before changing your Swoovr email.",
        _ => "We can't check your new email right now. Your Swoovr email hasn't changed. Please try again later.",
    };

    /// <summary>D77: the same words whatever the reason, so the screen never says whether an address was ever enrolled.</summary>
    public static bool BetaBlocked(SessionSummary? session) => session?.Beta is "notEnrolled" or "unavailable";

    /// <summary>
    /// The wire badges this client knows how to draw. #658 (D475): anything else is dropped, never drawn as the bot: a new
    /// server badge, a typo or an older client must not put "An official Swoovr bot" on a real member.
    /// </summary>
    public static bool KnownBadge(string badge) => badge is "founder" or "photoVerified" or "idVerified" or "staff" or "bot";

    /// <summary>The artwork kind for a known badge (check <see cref="KnownBadge"/> first; unknown values are refused).</summary>
    public static string BadgeKind(string badge) => badge switch
    {
        "founder" => "founding", "photoVerified" => "photo", "idVerified" => "id", "staff" => "staff", "bot" => "bot",
        _ => throw new ArgumentOutOfRangeException(nameof(badge), badge, "Unknown badge"),
    };

    /// <summary>
    /// Issue 494 (D406): Explore cards show badges in this order whatever the configured order is; a bot's only badge is the
    /// bot badge. #690 (D475): the profile uses the same order, so the founding bird comes after ID verified and before staff.
    /// Unknown badges are dropped (#658).
    /// </summary>
    private static readonly string[] CardOrder = ["idVerified", "photoVerified", "founder", "staff", "bot"];
    public static IReadOnlyList<Swoovr.Contracts.BadgeView> CardBadges(IReadOnlyList<Swoovr.Contracts.BadgeView> badges) => Ordered(badges, CardOrder);

    /// <summary>#690 (D475): the member's own Account verification list, top to bottom.</summary>
    private static readonly string[] OwnOrder = ["photoVerified", "idVerified", "founder", "staff", "bot"];
    public static IReadOnlyList<Swoovr.Contracts.BadgeView> OwnBadges(IReadOnlyList<Swoovr.Contracts.BadgeView> badges) => Ordered(badges, OwnOrder);

    private static IReadOnlyList<Swoovr.Contracts.BadgeView> Ordered(IReadOnlyList<Swoovr.Contracts.BadgeView> badges, string[] order) =>
        badges.Where(b => KnownBadge(b.Badge)).OrderBy(b => Array.IndexOf(order, b.Badge)).ToList();

    /// <summary>Issue 509 (D417): the badges someone doesn't hold, so a profile explains every one.</summary>
    public static IReadOnlyList<string> OtherBadges(IReadOnlyList<Swoovr.Contracts.BadgeView> held) => CardOrder.Where(b => held.All(h => h.Badge != b)).ToList();

    /// <summary>What a badge means, for the explanation on a card or profile.</summary>
    public static string BadgeMeaning(string badge) => badge switch
    {
        // D546 (issue 836): when it was checked, never when the photos were taken, and never a safety promise.
        "idVerified" => "Their ID document was checked.", "photoVerified" => "A person at Swoovr compared their profile photos with a photo of them. It shows when that check was done, not when the photos were taken, and it isn't a safety guarantee.",
        "founder" => "One of Swoovr's founding members.", "staff" => "Works at Swoovr.", "bot" => "An official Swoovr bot, not a person.",
        _ => throw new ArgumentOutOfRangeException(nameof(badge), badge, "Unknown badge"),
    };

    /// <summary>D546 (issue 836): the band other members see for how long ago Photo Verified was awarded. Never a date.</summary>
    public static string? PhotoVerifiedAge(string? band) => band switch
    {
        "under-1-month" => "Verified less than a month ago", "1-3-months" => "Verified 1 to 3 months ago",
        "3-6-months" => "Verified 3 to 6 months ago", "6-12-months" => "Verified 6 to 12 months ago", _ => null,
    };

    /// <summary>#658 (D475): one name per badge everywhere ("Founding member"), from <see cref="BadgeArtwork.Label"/>.</summary>
    public static string BadgeLabel(string badge) => BadgeArtwork.Label(BadgeKind(badge));

    public static string MethodLabel(string method) => method switch
    {
        // Keycloak 26.8.1 reports a passkey used on the sign-in form as the password method.
        "emailPassword" => "Password or passkey",
        "passkey" => "Passkey",
        "emailLink" => "Email sign-in link",
        "apple" => "Apple",
        "google" => "Google",
        // Keycloak records no method for the session it starts right after email-first sign-up.
        _ => "New account (just created)",
    };

    public static string AgeSaved(MemberAccount? account) =>
        account?.Age is { } years ? $"Saved. Your age shows as {years}." : "Saved. No age is shown.";

    public const string InvalidAge = "Check the date or age: it can't be in the future or over 120.";

    /// <summary>Result kind (for tests and markup hooks) and message for a coupon attempt.</summary>
    public static (string Result, string Message) Coupon(ApiResult<MemberAccount> result) => result.Code switch
    {
        null when result.Value is not null => ("ok", result.Value.Badges.Any(b => b.Badge == "founder") ? "Your founding status is restored." : "Code applied."),
        ProblemCodes.TooManyAttempts => ("limited", "Too many attempts. Try again in an hour."),
        _ => ("invalid", "That code can't be used."),
    };

    /// <summary>Issue 534 (owner wording): the support request for another ID check, filled in and editable; no identity
    /// details or verification tokens ever go in the link.</summary>
    public const string AnotherIdCheckSubject = "Request another ID verification check";
    public const string AnotherIdCheckBody = "My ID verification was unsuccessful and I have used my available ID check. I'd like to request another ID verification attempt.";
    public static string AnotherIdCheckHref => $"/me/support/new?subject={Uri.EscapeDataString(AnotherIdCheckSubject)}&body={Uri.EscapeDataString(AnotherIdCheckBody)}";
}
