namespace Swoovr.Domain;

/// <summary>
/// Issue 835 (D542, DEFAULT): how fresh a profile looks to others, and when to remind its owner to review it.
/// Viewers see one coarse band of when the member last changed what that viewer can see (ProfileShownChange), never a date
/// or time, and never a claim about when a photo was taken. The band has no effect on Explore, ranking or visibility.
/// The member gets one private reminder once their own <see cref="MemberProfile.PublicContentUpdatedAt"/> is older than
/// the reminder age, and no other until they update again.
/// </summary>
public static class ProfileFreshness
{
    /// <summary>Wire values for the band (Contracts' PersonProfile.Updated and MyProfileView.Updated).</summary>
    public const string Month = "month", ThreeMonths = "3-months", SixMonths = "6-months", Older = "older";

    /// <summary>The default reminder age, in days (`Profiles:Freshness:ReminderDays`; 0 turns reminders off).</summary>
    public const int ReminderDays = 180;

    /// <summary>The reminder's only wording, in the centre and on a lock screen: no name, mode or detail of what's old.</summary>
    public const string ReminderLine = "It's been a while since you updated your profile. Check that your photos and About still feel like you.";

    /// <summary>The bands: up to 31 days, 92 days, 183 days, then older. Whole UTC days, so the hour of an edit never shows.</summary>
    public static string? Band(DateTimeOffset? updated, DateTimeOffset now)
    {
        if (updated is not { } at) return null;
        var days = DateOnly.FromDateTime(now.UtcDateTime).DayNumber - DateOnly.FromDateTime(at.UtcDateTime).DayNumber;
        return days <= 31 ? Month : days <= 92 ? ThreeMonths : days <= 183 ? SixMonths : Older;
    }

    /// <summary>
    /// When a reminder is due: the member's last meaningful update, or (never updated since D542 began counting) when they
    /// finished their profile steps, is at least <paramref name="days"/> old. Null when nothing is due or reminders are off.
    /// </summary>
    public static DateTimeOffset? ReminderBasis(MemberProfile profile, DateTimeOffset now, int days)
    {
        if (days <= 0 || profile.Bot) return null;
        var basis = profile.PublicContentUpdatedAt ?? profile.OnboardingCompletedAt;
        return basis is { } at && at <= now.AddDays(-days) ? at : null;
    }

    /// <summary>One reminder per stale update: a new update starts a new key, so reminders never repeat for the same one.</summary>
    public static string Dedupe(DateTimeOffset basis) => "profile-review:" + basis.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// A reminder no longer applies once the member updated after the update it is about (the basis its dedupe key
    /// carries; PR 912 review round 6: so an update racing the sweep settles it whatever the two clocks read), or, for a key
    /// without one, after the reminder was written.
    /// </summary>
    public static bool Handled(DateTimeOffset reminderAt, DateTimeOffset? updated, string? dedupe = null) =>
        updated is { } at && (BasisOf(dedupe) is { } basis ? at > basis : at >= reminderAt);

    /// <summary>The update a reminder is about, read back from its dedupe key; null for any other key.</summary>
    public static DateTimeOffset? BasisOf(string? dedupe) =>
        dedupe is not null && dedupe.StartsWith("profile-review:", StringComparison.Ordinal)
            && long.TryParse(dedupe.AsSpan("profile-review:".Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ticks)
            && ticks >= DateTimeOffset.MinValue.UtcTicks && ticks <= DateTimeOffset.MaxValue.UtcTicks
            ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
}
