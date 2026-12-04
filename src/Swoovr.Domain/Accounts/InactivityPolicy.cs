namespace Swoovr.Domain;

/// <summary>
/// Issue 831 (D545): private reminders to a member who hasn't used Swoovr for a while while their profile is still shown.
/// <para>CONFIRMED (owner, 4 December 2026): optional reminders at 30, 60, 90 and 180 days; each offers the voluntary mode
/// pause (D535); nothing is ever paused, hidden or removed automatically; consent and quiet hours are respected; no mode is
/// named; scheduling is idempotent and stops once the member is active again. The 365-day retention-policy review is
/// documentation only (RETENTION-SCHEDULE): no code acts on it.</para>
/// <para>DEFAULT (builder): "using Swoovr" is the account's existing last-seen record (<see cref="Account.LastSeenAt"/>, any
/// signed-in request), counted in whole UTC days. One reminder per threshold per absence, only the highest one due (a member
/// first reached at 75 days gets the 60-day one, never 30 as well), and at most one re-engagement reminder (this or a profile
/// review reminder, D542) in any <see cref="Spacing"/>.</para>
/// </summary>
public static class InactivityPolicy
{
    /// <summary>The host switch (Privacy Notice gate, Q228).</summary>
    public const string Switch = "Notifications:Inactivity:Enabled";

    /// <summary>The reminder thresholds, in whole UTC days since the member last used Swoovr (CONFIRMED).</summary>
    public static readonly IReadOnlyList<int> Thresholds = [30, 60, 90, 180];

    /// <summary>Documentation only: inactive accounts are reviewed under the existing retention policy at this age. Nothing acts on it.</summary>
    public const int RetentionReviewDays = 365;

    /// <summary>At most one re-engagement reminder (inactivity or profile review) in this long.</summary>
    public static readonly TimeSpan Spacing = TimeSpan.FromDays(14);

    /// <summary>
    /// The only wording, in the centre and on a lock screen: no mode, no person, no count and no suggestion that anyone is
    /// waiting or interested. It offers the pause and says the member decides.
    /// </summary>
    public const string ReminderLine = "You haven't used Swoovr for a while, and your profile is still shown to other members. If you're taking a break, you can pause it from your profile and resume it whenever you like.";

    /// <summary>What the email says is waiting (it never says more).</summary>
    public const string EmailWhat = "a reminder about your profile while you're away";

    /// <summary>The UTC day a moment falls on.</summary>
    public static DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime);

    /// <summary>Whole UTC days between the day the member last used Swoovr and today.</summary>
    public static int DaysAway(DateTimeOffset lastSeen, DateTimeOffset now) => Day(now).DayNumber - Day(lastSeen).DayNumber;

    /// <summary>The highest threshold reached, or null before the first.</summary>
    public static int? Due(DateTimeOffset lastSeen, DateTimeOffset now)
    {
        var away = DaysAway(lastSeen, now);
        int? due = null;
        foreach (var threshold in Thresholds) if (away >= threshold) due = threshold;
        return due;
    }

    /// <summary>One reminder per threshold per absence: the key carries the day the absence began, so new activity starts over.</summary>
    public static string Dedupe(DateTimeOffset lastSeen, int threshold) =>
        "inactive:" + Day(lastSeen).DayNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + threshold.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The member has used Swoovr since the reminder was written, so it no longer applies (a waiting push retry is dropped).</summary>
    public static bool Handled(DateTimeOffset reminderAt, DateTimeOffset? lastSeen) => lastSeen is { } at && at > reminderAt;

    /// <summary>Another re-engagement reminder went out too recently for this one.</summary>
    public static bool TooSoon(DateTimeOffset? lastReminder, DateTimeOffset now) => lastReminder is { } at && now - at < Spacing;
}
