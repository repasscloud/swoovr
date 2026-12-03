namespace Swoovr.Domain;

// D528 (issue 823, epic 820): the details a Swoovr place can carry beyond its address: structured weekly opening hours in the
// venue's own time zone, a relative price level and the phone number's parts. Every value here is independently sourced or
// entered by staff; provider (Google) data is never stored in these fields unless the epic 820 release gate approves it.

/// <summary>
/// D528: how a weekday is open. A day missing from <see cref="PlaceOpeningHours.Days"/> is unknown, which is never the same
/// as closed.
/// </summary>
public enum PlaceDayState { Closed, Open, Open24Hours }

/// <summary>
/// D528: one opening on a weekday, in the venue's local wall-clock time. NextDay: it closes on the following day (overnight,
/// "12:00–02:00"); closing at midnight is 00:00 with NextDay. Without NextDay, Closes is after Opens.
/// </summary>
public sealed record PlaceInterval(TimeOnly Opens, TimeOnly Closes, bool NextDay = false);

/// <summary>D528: a weekday's hours. Intervals only when Open (one or more, in order, not overlapping).</summary>
public sealed record PlaceDayHours(DayOfWeek Day, PlaceDayState State, IReadOnlyList<PlaceInterval>? Intervals = null);

/// <summary>
/// D528: a place's usual weekly hours, in the venue's local time (its IANA time zone is kept separately). Weekdays follow
/// .NET and Google: Sunday is 0. Each listed day appears once; days left out are unknown. No special dates yet.
/// </summary>
public sealed record PlaceOpeningHours(IReadOnlyList<PlaceDayHours> Days);

/// <summary>D528: a relative price level, shown as $ to $$$$; never an amount. Unknown is stored as no value, never as free.</summary>
public enum SwoovrPlacePriceLevel { Free, Inexpensive, Moderate, Expensive, VeryExpensive }

/// <summary>D528: what a place's hours look like on the venue's own date "today": that day's hours, and an overnight opening
/// from the day before that is still running at the time asked.</summary>
public sealed record PlaceToday(DateOnly Date, PlaceDayHours Hours, PlaceInterval? FromYesterday);

public static class PlaceDetailsPolicy
{
    public const int IntervalsMax = 6, TimeZoneMax = 64, DependentLocalityMax = 80, RegionNameMax = 80;

    public static string Wire(SwoovrPlacePriceLevel? level) => level switch
    {
        SwoovrPlacePriceLevel.Free => "free", SwoovrPlacePriceLevel.Inexpensive => "inexpensive", SwoovrPlacePriceLevel.Moderate => "moderate",
        SwoovrPlacePriceLevel.Expensive => "expensive", SwoovrPlacePriceLevel.VeryExpensive => "very-expensive", _ => "unknown",
    };

    /// <summary>The price level for a wire value; "unknown" (and blank) is no level. False for anything else.</summary>
    public static bool TryPriceLevel(string? value, out SwoovrPlacePriceLevel? level)
    {
        level = null;
        switch (SwoovrPlacePolicy.Clean(value))
        {
            case null or "unknown": return true;
            case "free": level = SwoovrPlacePriceLevel.Free; return true;
            case "inexpensive": level = SwoovrPlacePriceLevel.Inexpensive; return true;
            case "moderate": level = SwoovrPlacePriceLevel.Moderate; return true;
            case "expensive": level = SwoovrPlacePriceLevel.Expensive; return true;
            case "very-expensive": level = SwoovrPlacePriceLevel.VeryExpensive; return true;
            default: return false;
        }
    }

    public static string Wire(DayOfWeek day) => day.ToString().ToLowerInvariant();
    public static DayOfWeek? Day(string? value) => Enum.TryParse<DayOfWeek>(value, true, out var day) && !int.TryParse(value, out _) ? day : null;
    public static string Wire(PlaceDayState state) => state switch { PlaceDayState.Closed => "closed", PlaceDayState.Open24Hours => "open-24h", _ => "open" };
    public static PlaceDayState? State(string? value) => value switch
    {
        "closed" => PlaceDayState.Closed, "open" => PlaceDayState.Open, "open-24h" => PlaceDayState.Open24Hours, _ => null,
    };

    /// <summary>
    /// True for an IANA zone this server knows by that name ("Australia/Adelaide"). Never a Windows name, a fixed offset or
    /// an Etc/ zone: hours are the venue's, so they follow its zone's daylight saving.
    /// </summary>
    public static bool ValidTimeZone(string? id)
    {
        if (SwoovrPlacePolicy.Clean(id) is not { } zone || zone.Length > TimeZoneMax || zone != id || !zone.Contains('/')
            || zone.StartsWith("Etc/", StringComparison.OrdinalIgnoreCase) || zone.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '-' or '+')))
            return false;
        try { return TimeZoneInfo.FindSystemTimeZoneById(zone) is { HasIanaId: true } found && found.Id == zone; }
        catch (TimeZoneNotFoundException) { return false; }
        catch (InvalidTimeZoneException) { return false; }
    }

    /// <summary>Why the hours can't be saved, or null.</summary>
    public static string? HoursProblem(PlaceOpeningHours? hours)
    {
        if (hours is null) return null;
        if (hours.Days is null) return "Give the opening hours for each day, or leave them unknown.";
        if (hours.Days.Select(d => d.Day).Distinct().Count() != hours.Days.Count || hours.Days.Any(d => !Enum.IsDefined(d.Day)))
            return "Give each day's hours once.";
        foreach (var day in hours.Days)
        {
            var intervals = day.Intervals ?? [];
            var name = day.Day.ToString();
            if (!Enum.IsDefined(day.State)) return $"Choose how {name} is open.";
            if (day.State != PlaceDayState.Open)
            {
                if (intervals.Count > 0) return $"{name} is {(day.State == PlaceDayState.Closed ? "closed" : "open 24 hours")}, so it has no times.";
                continue;
            }
            if (intervals.Count == 0) return $"Give {name}'s opening times, or mark it closed or open 24 hours.";
            if (intervals.Count > IntervalsMax) return $"Give up to {IntervalsMax} opening times for {name}.";
            for (var i = 0; i < intervals.Count; i++)
            {
                var interval = intervals[i];
                if (interval is null || interval.Opens.Second != 0 || interval.Closes.Second != 0 || interval.Opens.Millisecond != 0 || interval.Closes.Millisecond != 0)
                    return $"Give {name}'s times in hours and minutes.";
                if (!interval.NextDay && interval.Closes <= interval.Opens) return $"{name}: a time that closes before it opens closes the next day.";
                if (interval.NextDay && interval.Closes > interval.Opens) return $"{name}: an opening can't run past the same time the next day; mark the day open 24 hours.";
                if (interval.NextDay && i < intervals.Count - 1) return $"{name}: only the last opening of a day can run past midnight.";
                if (i > 0 && Start(interval) < End(intervals[i - 1])) return $"{name}: give the opening times in order, without overlaps.";
            }
        }
        // An overnight opening must end before the next day's first opening (Friday 12:00–02:00 and Saturday 01:00 clash).
        // One that closes at midnight (00:00 next day) takes nothing from the next day, so a 24-hour day may follow it
        // (PR 869 review).
        foreach (var day in hours.Days.Where(d => d.State == PlaceDayState.Open && d.Intervals is { Count: > 0 } list && list[^1] is { NextDay: true } last
            && last.Closes != TimeOnly.MinValue))
        {
            var next = hours.Days.FirstOrDefault(d => d.Day == (DayOfWeek)(((int)day.Day + 1) % 7));
            var close = day.Intervals![^1].Closes;
            if (next is { State: PlaceDayState.Open24Hours } || next is { State: PlaceDayState.Open, Intervals: { Count: > 0 } n } && n[0].Opens < close)
                return $"{day.Day}'s late opening runs into {next!.Day}'s hours.";
        }
        return null;
    }

    static int Start(PlaceInterval interval) => interval.Opens.Hour * 60 + interval.Opens.Minute;

    /// <summary>Minutes after the day's midnight when this interval closes (1440 + for the next day).</summary>
    static int End(PlaceInterval interval) => (interval.NextDay ? 1440 : 0) + interval.Closes.Hour * 60 + interval.Closes.Minute;

    /// <summary>
    /// The venue's hours on its own date at this instant, or null when that can't be said reliably: no valid zone, no hours,
    /// or today's hours unknown. The viewer's time zone never takes part.
    /// </summary>
    public static PlaceToday? Today(PlaceOpeningHours? hours, string? timeZone, DateTimeOffset now)
    {
        if (hours?.Days is null || !ValidTimeZone(timeZone)) return null;
        var local = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(timeZone!));
        var date = DateOnly.FromDateTime(local.DateTime);
        var today = hours.Days.FirstOrDefault(d => d.Day == date.DayOfWeek);
        if (today is null) return null;
        var yesterday = hours.Days.FirstOrDefault(d => d.Day == date.AddDays(-1).DayOfWeek);
        var clock = TimeOnly.FromDateTime(local.DateTime);
        var carried = yesterday is { State: PlaceDayState.Open, Intervals: { Count: > 0 } list } && list[^1] is { NextDay: true } late && clock < late.Closes ? late : null;
        return new(date, today, carried);
    }

    /// <summary>
    /// Open at this local wall-clock time by the weekly hours: true, false, or null when the hours for it are unknown. An
    /// overnight opening counts on the next morning too.
    /// </summary>
    public static bool? OpenAt(PlaceOpeningHours? hours, DateTime local)
    {
        if (hours?.Days is null) return null;
        var clock = TimeOnly.FromDateTime(local);
        var yesterday = hours.Days.FirstOrDefault(d => d.Day == local.AddDays(-1).DayOfWeek);
        if (yesterday is { State: PlaceDayState.Open, Intervals: { Count: > 0 } list } && list[^1] is { NextDay: true } late && clock < late.Closes) return true;
        var today = hours.Days.FirstOrDefault(d => d.Day == local.DayOfWeek);
        return today?.State switch
        {
            null => null,
            PlaceDayState.Closed => false,
            PlaceDayState.Open24Hours => true,
            _ => today.Intervals!.Any(i => clock >= i.Opens && (i.NextDay || clock < i.Closes)),
        };
    }
}
