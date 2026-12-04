namespace Swoovr.Domain;

/// <summary>
/// Issue 830 (D544): active-member Explore filters and privacy-aware activity indicators.
/// <para>CONFIRMED (owner, 4 December 2026): opt-in participation, the same on every plan, broad bands only, never a time, no
/// ranking change, online and recent visibility separate from participation, no probing through counts or caches.</para>
/// <para>DEFAULT (builder): meaningful activity is what <see cref="OnlineStatusPolicy.Counts"/> counts (a member's own
/// foreground request; never page polling, background refreshes, push token registration or the live messaging connection).
/// Online is <see cref="OnlineStatusPolicy.Window"/> (5 minutes, D410). Recent activity is kept as a UTC day only
/// (<see cref="MemberProfile.ActiveOn"/>), so windows and bands are counted in whole UTC days: "the last N days" includes
/// activity on the UTC day N days ago and every day since, whatever the viewer's or the member's time zone.</para>
/// </summary>
public static class ActivityPolicy
{
    /// <summary>Filter wire values. All (or null) leaves activity out of Explore.</summary>
    public const string All = "all", Online = "online", Day = "24h", ThreeDays = "3d", Week = "7d", TwoWeeks = "14d", Month = "30d";

    /// <summary>Every filter value, in the order the filter lists them.</summary>
    public static readonly IReadOnlyList<string> Filters = [All, Online, Day, ThreeDays, Week, TwoWeeks, Month];

    /// <summary>Public band wire values on a profile: active in the last day, week or month. Nothing older is ever shown.</summary>
    public const string BandDay = "day", BandWeek = "week", BandMonth = "month";

    /// <summary>The whole UTC days a recent-activity filter reaches back; null for All and Online.</summary>
    public static int? Days(string? filter) => filter switch
    {
        Day => 1, ThreeDays => 3, Week => 7, TwoWeeks => 14, Month => 30, _ => null,
    };

    /// <summary>A value the filter accepts (null is All).</summary>
    public static bool Known(string? filter) => filter is null || Filters.Contains(filter);

    /// <summary>The UTC day for a moment.</summary>
    public static DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(now.UtcDateTime);

    /// <summary>The first UTC day a recent-activity window includes.</summary>
    public static DateOnly From(int days, DateTimeOffset now) => Today(now).AddDays(-days);

    /// <summary>
    /// The filters this viewer may use now. Mutual, like online status (D410): a viewer takes part in activity filters before
    /// they can filter by anyone's activity, shows their own online status before Online now, and shows their own recent
    /// activity before Active in the last …. Every plan alike. Empty when the host doesn't offer activity filters.
    /// </summary>
    public static IReadOnlyList<string> Usable(bool enabled, bool onlineOffered, MemberProfile viewer)
    {
        if (!enabled || viewer.Bot || !viewer.ActivityFilters) return [All];
        var usable = new List<string> { All };
        if (onlineOffered && viewer.ShowOnline) usable.Add(Online);
        if (viewer.ShowRecentActivity) usable.AddRange([Day, ThreeDays, Week, TwoWeeks, Month]);
        return usable;
    }

    /// <summary>The filter as it applies: a saved value the viewer can't use now (they turned a switch off) is All.</summary>
    public static string Effective(string? saved, bool enabled, bool onlineOffered, MemberProfile viewer) =>
        saved is not null && saved != All && Usable(enabled, onlineOffered, viewer).Contains(saved) ? saved : All;

    /// <summary>
    /// Whether a person is in a constrained activity filter. Only people who take part and show the matching signal; never an
    /// official bot. The candidate query applies the same rule in SQL; this is its one source in code.
    /// </summary>
    public static bool Includes(string filter, MemberProfile person, DateTimeOffset now)
    {
        if (filter == All) return true;
        if (person.Bot || !person.ActivityFilters) return false;
        if (filter == Online) return person.ShowOnline && person.ActiveAt is { } at && at > now - OnlineStatusPolicy.Window;
        return Days(filter) is { } days && person.ShowRecentActivity && person.ActiveOn is { } on && on >= From(days, now);
    }

    /// <summary>
    /// The broad band a viewer sees on a person's profile: "day" (active today or yesterday, UTC), "week" (within 7 UTC days)
    /// or "month" (within 30), else nothing. Mutual: both show their recent activity. Never for official bots or oneself.
    /// </summary>
    public static string? Band(bool enabled, MemberProfile viewer, MemberProfile person, DateTimeOffset now)
    {
        if (!enabled || !viewer.ShowRecentActivity || !person.ShowRecentActivity || person.Bot || viewer.AccountId == person.AccountId) return null;
        return OwnBand(person.ActiveOn, now);
    }

    /// <summary>The band for a stored day (also the member's own view of what others see).</summary>
    public static string? OwnBand(DateOnly? activeOn, DateTimeOffset now)
    {
        if (activeOn is not { } on) return null;
        var days = Today(now).DayNumber - on.DayNumber;
        return days < 0 ? BandDay : days <= 1 ? BandDay : days <= 7 ? BandWeek : days <= 30 ? BandMonth : null;
    }
}
