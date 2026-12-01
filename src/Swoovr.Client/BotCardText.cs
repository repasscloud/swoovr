namespace Swoovr.Client;

/// <summary>
/// D507 (#765): the member web's routes for a bot card's link keys (Swoovr.Domain.BotLinks). A key this client doesn't know
/// has no route, and the option is shown without a link, so a card can never send a member somewhere unexpected.
/// </summary>
public static class BotCardText
{
    public static string? Path(string? key, string? mode) => key switch
    {
        "explore" => mode is { Length: > 0 } ? "/explore?mode=" + Uri.EscapeDataString(mode) : "/explore",
        "profile" => "/me/profile",
        "photos" => "/me/photos",
        "safety" => "/me/safety",
        "safety-advice" => "/safety/advice",
        "report" => "/me/safety/report",
        "meeting-safety" => "/me/meeting-safety",
        "support" => "/me/support",
        "connections" => "/connections",
        "travel" => "/travel",
        "community-guidelines" => "/community-guidelines",
        _ => null,
    };

    public const string Stale = "That card has already been answered. Choose from the newest one.";
}
