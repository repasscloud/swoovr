namespace Swoovr.Client;

/// <summary>
/// Issue 830 (D544): the words for activity filters and the broad recent-activity band. Never a time or a date.
/// </summary>
public static class ActivityText
{
    /// <summary>The filter's choices, in order, by wire value.</summary>
    public static readonly IReadOnlyList<(string Value, string Label)> Filters =
    [
        ("all", "Everyone"), ("online", "Online now"), ("24h", "Active in the last 24 hours"), ("3d", "Active in the last 3 days"),
        ("7d", "Active in the last 7 days"), ("14d", "Active in the last 14 days"), ("30d", "Active in the last 30 days"),
    ];

    /// <summary>The filter's hint when the member can't use any of it yet.</summary>
    public const string Off = "To filter by activity, turn on Include me in activity filters, and Show when I'm online or Show my recent activity, in your profile.";

    /// <summary>The filter's hint once it can be used.</summary>
    public const string Hint = "Only people who chose to be included. Everyone else still shows when this is Everyone.";

    /// <summary>A viewer's band on someone's profile, or null for none.</summary>
    public static string? Band(string? band) => band switch
    {
        "day" => "Active in the last day",
        "week" => "Active in the last week",
        "month" => "Active in the last month",
        _ => null,
    };

    /// <summary>The tooltip beside a viewer's band.</summary>
    public const string Meaning = "A broad band they chose to show. It never says when they were last here.";

    /// <summary>The member's own settings help.</summary>
    public const string RecentHelp = "Members who show theirs too see a broad band on your profile, like Active in the last week. Never a time.";
    public const string FiltersHelp = "Lets members who are included too find you with Online now or Active in the last … filters. You still show to everyone browsing all members.";

    /// <summary>What others see now, on the member's own settings.</summary>
    public static string? Own(string? band) => Band(band) is { } label ? "Others who show theirs see: " + label + "." : null;
}
