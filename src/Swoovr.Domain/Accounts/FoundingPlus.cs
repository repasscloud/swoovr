using System.Globalization;

namespace Swoovr.Domain;

/// <summary>
/// The free Swoovr Plus that comes with founding membership (issue 944, D562, B053, B128).
/// <para>CONFIRMED (owner, 27 December 2026): it ends three calendar months after its recorded start, with notice 7 days and
/// 1 day before; a founder already past three months gets the 7-day notice first. The founding badge is permanent.</para>
/// <para>DEFAULT (builder): a grant or a restore stores the end (<see cref="MemberProfile.FoundingPlusEndsAt"/>). A founder from
/// before D562 has none, and keeps Plus until the 7-day notice goes out, which stores the later of the recorded end and seven
/// days from then. Removing, reinstating or restoring a founder never moves the end.</para>
/// </summary>
public static class FoundingPlus
{
    public const int Months = 3;

    /// <summary>What the email says is waiting (it never says more).</summary>
    public const string EmailWhat = "a notice about your free Swoovr Plus";

    /// <summary>The lock-screen line, whatever the preview setting.</summary>
    public const string PushLine = "Your free Swoovr Plus ends soon. Open Swoovr to see when.";

    private static DateTimeOffset? Start(MemberProfile profile) => profile.FounderEntitlementFrom ?? profile.FoundingSince;

    /// <summary>Three calendar months after the recorded start; null when no start was recorded.</summary>
    public static DateTimeOffset? RecordedEnd(MemberProfile profile) => Start(profile)?.AddMonths(Months);

    /// <summary>Whether founding membership gives Plus right now.</summary>
    public static bool Active(MemberProfile profile, DateTimeOffset now) => profile.FoundingMember
        && !(Start(profile) > now) && (profile.FoundingPlusEndsAt is not { } end || end > now);

    /// <summary>The end to show: the stored one, else the recorded one while it is still ahead (before a notice sets the real one).</summary>
    public static DateTimeOffset? ShownEnd(MemberProfile profile, DateTimeOffset now) =>
        !profile.FoundingMember ? null : profile.FoundingPlusEndsAt ?? (RecordedEnd(profile) is { } end && end > now ? end : null);

    /// <summary>The notice due now (7 or 1 days before) and the end it announces, or null. Without a stored end it is always the 7-day one.</summary>
    public static (int Days, DateTimeOffset EndsAt)? Due(MemberProfile profile, DateTimeOffset now)
    {
        if (!profile.FoundingMember) return null;
        var week = now.AddDays(7);
        if (profile.FoundingPlusEndsAt is not { } end) return RecordedEnd(profile) is { } recorded && recorded > week ? null : (7, week);
        return end <= now || end > week ? null : (end <= now.AddDays(1) ? 1 : 7, end);
    }

    public static string Dedupe(int days) => "founding-plus-ends:" + days.ToString(CultureInfo.InvariantCulture);

    /// <summary>The notification centre's line (B053: the date, the plan that follows and where to see it).</summary>
    public static string Title(DateTimeOffset endsAt, DateTimeOffset now)
    {
        var date = endsAt.UtcDateTime.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        return endsAt > now
            ? $"Your free Swoovr Plus ends on {date}. After that your plan is Swoovr Free, and you keep your founding member badge. Open Membership & billing to see your plan."
            : $"Your free Swoovr Plus ended on {date}. You keep your founding member badge. Open Membership & billing to see your plan.";
    }

    /// <summary>D65: a restored founder keeps the place's original dates and any announced end, so the free period never restarts.</summary>
    public static void Restore(MemberProfile profile, FounderPlace place)
    {
        (profile.FoundingMember, profile.FounderPlace, profile.FoundingSince) = (true, place.Place, place.GrantedAt);
        profile.FounderEntitlementFrom ??= place.GrantedAt;
        profile.FoundingPlusEndsAt ??= place.PlusEndsAt ?? RecordedEnd(profile);
    }
}
