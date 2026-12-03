using System.Globalization;
using Swoovr.Contracts;

namespace Swoovr.Admin;

/// <summary>Issue 683 (D483): wording for Admin → Bots and the account page's Bot section. The API authorises every change.</summary>
public static class BotText
{
    /// <summary>The four connection modes (CONFIRMED D92), in their usual order.</summary>
    public static readonly (string Id, string Label)[] Modes = [("dating", "Dating"), ("friends", "Friends"), ("activities", "Activities"), ("business", "Business")];
    public const string Everywhere = "*";
    public const int DisplayNameMax = 40;
    /// <summary>D494 (issue 735): BotProfiles.WelcomeMax.</summary>
    public const int WelcomeMax = 1000;
    public const string WelcomeHelp = "The bot accepts every connection request straight away. If you write a welcome, it sends it as the first message in the new chat. Leave it blank to just accept.";

    public static string Mode(string id) => Modes.FirstOrDefault(m => m.Id == id).Label ?? id;

    public static string Market(string id, IReadOnlyList<MarketAdminView>? markets) =>
        id == Everywhere ? "Every open market" : markets?.FirstOrDefault(m => m.Id == id)?.Name ?? id;

    /// <summary>"Dating, Friends" or "Nowhere", for a list of modes or markets.</summary>
    public static string List(IEnumerable<string> labels) => string.Join(", ", labels) is { Length: > 0 } text ? text : "Nowhere";

    public static string SignIn(bool signIn) => signIn ? "Member account (signs in)" : "No sign-in";

    /// <summary>Issue 763 (D505): the Profile editor's words. Plain text only; the API checks every limit and list again.</summary>
    public const string ProfileHelp = "Plain text only. Members see these on the bot's profile, with the grey bird and \u201cOfficial Swoovr Bot\u201d. Leave a field blank to leave it out.";
    public const string PhotoHelp = "One photo for every mode: a JPEG, PNG or WebP up to 10 MB, at least 200 pixels on each side. It is checked like a member's photo and shows once it passes. Without a photo, members see the grey bird.";
    public const string PhotoSignsIn = "This bot is a member account that signs in, so it manages its own photos.";

    /// <summary>Issue 763: a photo's state for staff (the member photo states).</summary>
    public static string PhotoState(string state) => state switch
    {
        "approved" => "Approved and showing",
        "checking" => "Being checked",
        "in-review" => "Waiting for photo review",
        _ => "Not approved",
    };

    public static string ProfileRefusal(int status, string? code) => (status, code) switch
    {
        (409, "revision-conflict") => "Someone saved this bot's profile since you opened it, so your changes weren't saved. The latest version is shown; make your changes again.",
        (400, "unknown-language") => "Choose only the listed languages.",
        (400, "unknown-capability") => "Choose only the listed capabilities.",
        (400, "invalid-profile") => $"Write a headline of up to {Swoovr.Client.BotProfileText.HeadlineMax} characters, a short bio of up to {Swoovr.Client.BotProfileText.ShortBioMax} and a description of up to {Swoovr.Client.BotProfileText.DescriptionMax:N0}, as plain text.",
        _ => Refusal(status, code),
    };

    public static string PhotoRefusal(int status, string? code) => (status, code) switch
    {
        (_, "photo-too-big") => "Photos can be up to 10 MB.",
        (_, "photo-unsupported") => "Use a JPEG, PNG or WebP photo (not animated).",
        (_, "photo-invalid") => "That photo couldn't be read. Choose a photo at least 200 pixels on each side.",
        (_, "photo-refused") => "That file can't be used. Choose a different photo.",
        (_, "photo-check-unavailable") => "Photos can't be checked right now. Try again in a few minutes.",
        (_, "media-unavailable") => "Photos aren't available right now.",
        (409, "bot-signs-in") => PhotoSignsIn,
        _ => Refusal(status, code),
    };

    public static string Refusal(int status, string? code) => (status, code) switch
    {
        (400, "unknown-mode") => "Choose only the listed connection modes.",
        (400, "unknown-market") => "Choose only listed markets, or every open market.",
        (400, "invalid-message") => $"Write a welcome message of up to {WelcomeMax:N0} characters, or leave it blank.",
        (400, _) => $"Give the bot a display name of up to {DisplayNameMax} characters.",
        (404, "not-a-bot") => "This account isn't an official bot.",
        (409, "bot-profile-without-sign-in") => "A bot profile created in Admin stays a bot. Authorise no modes or markets to list it nowhere.",
        _ => AdminText.Refusal(status, code),
    };
}

/// <summary>D510 (#768): wording for Admin → Bot conversations.</summary>
public static class BotHandoffText
{
    /// <summary>D527 (#860): shown in the thread of a request that shares only its question (its consent didn't cover follow-ups, or the switch is off).</summary>
    public const string ConversationOff = "Only the question is shared for this request. Messages the member sends after it stay in their chat with the bot.";
    public const string ReleaseHelp = "Put it back in the queue, unassigned, for someone else to pick up.";

    /// <summary>D541 (#893): waiting or claimed; a resolved or cancelled request opens read-only.</summary>
    public static bool Open(string status) => status is "pending" or "assigned";
    public static string Initial(string? name) => name is { Length: > 0 } n ? char.ToUpperInvariant(n.Trim()[0]).ToString() : "?";
    public static string? Tone(string status) => status switch { "pending" => "pending", "resolved" => "quiet", "cancelled" => "revoked", _ => null };
    /// <summary>D541: the chat's day dividers and message times are UTC, as everywhere in Admin.</summary>
    public static string Day(DateTimeOffset at) => at.ToUniversalTime().ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture) + " (UTC)";
    public static string Time(DateTimeOffset at) => at.ToUniversalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
    public static string Locked(string status, DateTimeOffset? closedAt) =>
        (status == "resolved" ? "Resolved" : "Cancelled") + (closedAt is { } at ? " " + AccountLabels.When(at) : "") + ". This conversation is locked.";

    public static string Status(string status) => status switch
    {
        "pending" => "Waiting", "assigned" => "Claimed", "resolved" => "Resolved", "cancelled" => "Cancelled", _ => status,
    };

    public static string Cancel(string? reason) => reason switch
    {
        "member" => "The member closed it", "staff" => "Cancelled by staff", "closed" => "The chat closed", "deleted" => "The account was deleted", _ => "",
    };

    public static string Refusal(int status, string? code) => code switch
    {
        "bot-handoff-changed" => "Someone else changed this. It has been reloaded; try again.",
        "bot-handoff-closed" => "This conversation is already resolved or cancelled.",
        "bot-handoff-not-assignee" => "Someone else is looking at this. Claim it first (Admins can take it over).",
        "bot-handoff-chat-closed" => "The chat is closed, so a reply can't be sent. Resolve or cancel it.",
        "bot-handoff-not-claimed" => "Nobody has claimed this, so there's nothing to release.",
        "invalid-message" => "Write 1 to 2,000 characters.",
        _ => AdminText.Refusal(status, code),
    };
}

/// <summary>D511 (#769): wording for Admin → Bot insights.</summary>
public static class BotInsightText
{
    public const string Explainer = "What official bots answered, by topic and mode, and how often a question went to the team. Counts only: no messages, no members. Counts from 1 to 4 show as “fewer than 5”.";
    public static string Count(int? count) => count is { } n ? n.ToString("N0") : "Fewer than 5";
    public static string Metric(string metric) => metric switch
    {
        "answered" => "Answered", "fallback" => "Couldn't answer", "handoff-offered" => "Offered the team", "handoff-accepted" => "Passed to the team",
        "handoff-declined" => "Declined the team", "handoff-cancelled" => "Request cancelled", "handoff-resolved" => "Resolved by the team", "topic" => "Topic reached", _ => metric,
    };
}
