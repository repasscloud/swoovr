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
    public const string Explainer = "Questions members chose to pass on when an official bot couldn't answer. You see only the question, the member's display name and which bot, never the rest of the chat. Replies appear in the chat as “Swoovr team”. No reply time is promised.";
    public const string Safety = "If a question is about someone's safety, reply with how to use Report or Safety in the app, or open the member's account to start a case. Nothing here is forwarded automatically.";

    public static string Status(string status) => status switch
    {
        "pending" => "Waiting", "assigned" => "Claimed", "resolved" => "Resolved", "cancelled" => "Cancelled", _ => status,
    };

    public static string Cancel(string? reason) => reason switch
    {
        "member" => "The member cancelled it", "staff" => "Cancelled by staff", "closed" => "The chat closed", "deleted" => "The account was deleted", _ => "",
    };

    public static string Refusal(int status, string? code) => code switch
    {
        "bot-handoff-changed" => "Someone else changed this. It has been reloaded; try again.",
        "bot-handoff-closed" => "This conversation is already resolved or cancelled.",
        "bot-handoff-not-assignee" => "Someone else is looking at this. Claim it first (Admins can take it over).",
        "bot-handoff-chat-closed" => "The chat is closed, so a reply can't be sent. Resolve or cancel it.",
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
