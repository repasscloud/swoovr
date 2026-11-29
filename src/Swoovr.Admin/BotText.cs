using Swoovr.Contracts;

namespace Swoovr.Admin;

/// <summary>Issue 683 (D483): wording for Admin → Bots and the account page's Bot section. The API authorises every change.</summary>
public static class BotText
{
    /// <summary>The four connection modes (CONFIRMED D92), in their usual order.</summary>
    public static readonly (string Id, string Label)[] Modes = [("dating", "Dating"), ("friends", "Friends"), ("activities", "Activities"), ("business", "Business")];
    public const string Everywhere = "*";
    public const int DisplayNameMax = 40;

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
        (400, _) => $"Give the bot a display name of up to {DisplayNameMax} characters.",
        (404, "not-a-bot") => "This account isn't an official bot.",
        (409, "bot-profile-without-sign-in") => "A bot profile created in Admin stays a bot. Authorise no modes or markets to list it nowhere.",
        _ => AdminText.Refusal(status, code),
    };
}
