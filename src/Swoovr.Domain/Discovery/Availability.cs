namespace Swoovr.Domain;

/// <summary>D526 (Q210 210.1 A, #59): how long an "Available for…" status lasts.</summary>
public enum AvailabilityChoice { TwoHours, UntilMidnight, ThisWeekend }

/// <summary>
/// D526 (Q210, #59): a member's "Available for…" status. One row per member; setting a new one replaces it and "End now"
/// deletes it. Shown only in <see cref="Modes"/>, and only where the member is already shown (DiscoveryEligibility.ShownIn).
/// <see cref="Until"/> is worked out on the server when it is set (<see cref="AvailabilityPolicy.EndsAt"/>); a status is ignored
/// from that moment on (<see cref="AvailabilityPolicy.Active"/>) and a periodic sweep deletes it.
/// </summary>
public sealed class MemberAvailability
{
    public Guid AccountId { get; set; }
    /// <summary>The connection modes the member picked (at least one, each enabled when it was set).</summary>
    public List<string> Modes { get; set; } = [];
    public AvailabilityChoice Choice { get; set; }
    /// <summary>The IANA time zone the end was worked out in: an active trip's destination, else the Home city, else UTC.</summary>
    public string TimeZone { get; set; } = "UTC";
    /// <summary>When it ends (UTC).</summary>
    public DateTimeOffset Until { get; set; }
    public DateTimeOffset SetAt { get; set; }
}

/// <summary>
/// D526 (Q210 A, owner 30 November 2026; time zone owner 1 December 2026): the rules for "Available for…".
/// <list type="bullet">
/// <item>Two hours: now plus two hours.</item>
/// <item>Until midnight: the next 00:00 in the member's time zone.</item>
/// <item>This weekend: Sunday 23:59:59 local. Monday to Friday it means the coming weekend and shows at once; Saturday or
/// Sunday, this weekend.</item>
/// </list>
/// The time zone is an active, checked-in trip's destination, otherwise the Home city, otherwise UTC (an unknown zone counts
/// as UTC). A local time that doesn't exist (a daylight-saving gap) moves forward to the first one that does; a local time
/// that happens twice (clocks going back) takes the first for midnight and the second for the end of Sunday, so a status
/// never ends early and never runs past the day it names.
/// </summary>
public static class AvailabilityPolicy
{
    public static readonly TimeSpan TwoHours = TimeSpan.FromHours(2), PurgeEvery = TimeSpan.FromMinutes(15);
    public const string Utc = "UTC";

    public static string Wire(AvailabilityChoice choice) => choice switch
    {
        AvailabilityChoice.TwoHours => "two-hours",
        AvailabilityChoice.UntilMidnight => "until-midnight",
        _ => "this-weekend",
    };

    public static AvailabilityChoice? Parse(string? value) => value switch
    {
        "two-hours" => AvailabilityChoice.TwoHours,
        "until-midnight" => AvailabilityChoice.UntilMidnight,
        "this-weekend" => AvailabilityChoice.ThisWeekend,
        _ => null,
    };

    /// <summary>What others read, in the owner's words (Q210.1): "2 hours, until midnight or this weekend".</summary>
    public static string Label(AvailabilityChoice choice) => choice switch
    {
        AvailabilityChoice.TwoHours => "Available for 2 hours",
        AvailabilityChoice.UntilMidnight => "Available until midnight",
        _ => "Available this weekend",
    };

    /// <summary>The owner's order: an active checked-in trip's destination, then the Home city, then UTC. Unknown zones are skipped.</summary>
    public static string ZoneFor(string? activeTripZone, string? homeZone) =>
        new[] { activeTripZone, homeZone }.FirstOrDefault(z => Find(z) is not null) ?? Utc;

    public static TimeZoneInfo? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
    }

    /// <summary>When a status chosen now ends, in UTC.</summary>
    public static DateTimeOffset EndsAt(AvailabilityChoice choice, string timeZone, DateTimeOffset now)
    {
        if (choice == AvailabilityChoice.TwoHours) return (now + TwoHours).ToUniversalTime();
        var zone = Find(timeZone) ?? TimeZoneInfo.Utc;
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime.Date;
        return choice == AvailabilityChoice.UntilMidnight
            ? ToUtc(local.AddDays(1), zone, latest: false)
            : ToUtc(local.AddDays(((int)DayOfWeek.Sunday - (int)local.DayOfWeek + 7) % 7).AddHours(23).AddMinutes(59).AddSeconds(59), zone, latest: true);
    }

    /// <summary>A wall-clock time in a zone as a UTC instant, through daylight-saving changes (see the class summary).</summary>
    public static DateTimeOffset ToUtc(DateTime local, TimeZoneInfo zone, bool latest)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // A gap: the first minute after it (gaps are whole minutes; at most a few hours).
        for (var i = 0; i < 24 * 60 && zone.IsInvalidTime(local); i++) local = local.AddMinutes(1).AddSeconds(-local.Second);
        var offset = zone.IsAmbiguousTime(local)
            ? (latest ? zone.GetAmbiguousTimeOffsets(local).Min() : zone.GetAmbiguousTimeOffsets(local).Max())
            : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    /// <summary>A status counts only before its end; expired rows waiting for the sweep are never shown or matched.</summary>
    public static bool Active(MemberAvailability? status, DateTimeOffset now) => status is not null && status.Until > now;

    /// <summary>Whether the status shows in this mode. The caller has already decided the member is shown there (ShownIn).</summary>
    public static bool ShowsIn(MemberAvailability? status, string modeId, DateTimeOffset now) => Active(status, now) && status!.Modes.Contains(modeId);

    /// <summary>Whether it shows anywhere among the modes the viewer may see (a profile page's shown modes).</summary>
    public static bool ShowsInAny(MemberAvailability? status, IEnumerable<string> shownModes, DateTimeOffset now) =>
        Active(status, now) && shownModes.Any(status!.Modes.Contains);

    public enum Refusal { None, UnknownChoice, NoModes, ModeNotEnabled, Bot }

    /// <summary>A choice, at least one mode, each among the member's enabled modes; official bots never have one.</summary>
    public static Refusal Check(string? choice, IReadOnlyCollection<string>? modes, IReadOnlySet<string> enabledModes, bool bot)
    {
        if (bot) return Refusal.Bot;
        if (Parse(choice) is null) return Refusal.UnknownChoice;
        if (modes is null || modes.Count == 0) return Refusal.NoModes;
        return modes.All(enabledModes.Contains) ? Refusal.None : Refusal.ModeNotEnabled;
    }
}
