namespace Swoovr.Client;

/// <summary>
/// Issue 835 (D542): the words for a profile's coarse "updated" band. Never a date, and never a claim that photos are recent:
/// the band says when the member last changed what you can see, not when a photo was taken.
/// </summary>
public static class ProfileFreshnessText
{
    /// <summary>"Profile updated in the last month" and so on, or null for no band.</summary>
    public static string? Label(string? band) => band switch
    {
        "month" => "Profile updated in the last month",
        "3-months" => "Profile updated in the last 3 months",
        "6-months" => "Profile updated in the last 6 months",
        "older" => "Profile updated more than 6 months ago",
        _ => null,
    };

    /// <summary>The tooltip beside a viewer's band.</summary>
    public const string Meaning = "When they last changed what you can see here. It doesn't say when any photo was taken.";

    /// <summary>The member's own line on their profile editor.</summary>
    public static string? Own(string? band) => Label(band) is { } label
        ? label.Replace("Profile updated", "You last updated your profile", StringComparison.Ordinal) + "."
        : null;

    /// <summary>What others see of it, for the member's own editor.</summary>
    public const string OwnHelp = "Members who can see your profile see only a broad band like this, never a date. Changes only you can see, and changes made by Swoovr, don't count.";

    /// <summary>The member's own nudge once a review reminder is due.</summary>
    public const string Review = "It's been a while. Check that your photos and About still feel like you.";
}
