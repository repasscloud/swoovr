using System.Globalization;
using Swoovr.Contracts;

namespace Swoovr.Client;

/// <summary>
/// D528 (issue 823): how a place's details read, shared by Admin › Places (the hours editor) and the member place card.
/// Day names, the first day of the week and the time format follow the reader's culture; the hours themselves are always
/// the venue's local time.
/// </summary>
public static class PlaceDetailsText
{
    /// <summary>The order Admin's weekly editor lists days in (Monday first) and its form field names use.</summary>
    public static readonly DayOfWeek[] EditorWeek = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    public static readonly (string Value, string Label)[] PriceLevels =
        [("unknown", "Not known"), ("free", "Free"), ("inexpensive", "$ · Inexpensive"), ("moderate", "$$ · Moderate"), ("expensive", "$$$ · Expensive"), ("very-expensive", "$$$$ · Very expensive")];

    public static readonly (string Value, string Label)[] Kinds = [("cafe", "Café"), ("bar", "Bar"), ("restaurant", "Restaurant"), ("park", "Park"), ("venue", "Venue"), ("landmark", "Landmark"),
        ("event-space", "Event space"), ("cinema", "Cinema"), ("entertainment", "Entertainment"), ("sport-recreation", "Sport & recreation"), ("museum-gallery", "Museum & gallery"), ("shopping", "Shopping")];

    public static string KindLabel(string kind) => Kinds.FirstOrDefault(k => k.Value == kind).Label ?? kind;

    /// <summary>
    /// The price level as shown ($ to $$$$, a relative level, never an amount) and its spoken label; null when unknown,
    /// so unknown is never shown, least of all as free.
    /// </summary>
    public static (string Symbol, string Label)? Price(string? level) => level switch
    {
        "free" => ("Free", "Free"),
        "inexpensive" => ("$", "Inexpensive, 1 of 4"),
        "moderate" => ("$$", "Moderate, 2 of 4"),
        "expensive" => ("$$$", "Expensive, 3 of 4"),
        "very-expensive" => ("$$$$", "Very expensive, 4 of 4"),
        _ => null,
    };

    public static DayOfWeek? Day(string? wire) => Enum.TryParse<DayOfWeek>(wire, true, out var day) && !int.TryParse(wire, out _) ? day : null;
    public static string Wire(DayOfWeek day) => day.ToString().ToLowerInvariant();

    /// <summary>The week in the culture's order (Monday first in en-AU, Sunday first in en-US).</summary>
    public static IReadOnlyList<DayOfWeek> Week(CultureInfo culture) =>
        Enumerable.Range(0, 7).Select(i => (DayOfWeek)(((int)culture.DateTimeFormat.FirstDayOfWeek + i) % 7)).ToList();

    public static string DayName(DayOfWeek day, CultureInfo culture) => culture.DateTimeFormat.GetDayName(day);

    /// <summary>"HH:mm" in the culture's short time format ("14:00", "2:00 PM").</summary>
    public static string Time(string hhmm, CultureInfo culture) =>
        TimeOnly.TryParseExact(hhmm, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time.ToString(culture.DateTimeFormat.ShortTimePattern, culture) : hhmm;

    public static string Interval(SwoovrPlaceInterval interval, CultureInfo culture) =>
        $"{Time(interval.Opens, culture)} – {(interval.NextDay && interval.Closes == "00:00" ? "midnight" : Time(interval.Closes, culture) + (interval.NextDay ? " (next day)" : ""))}";

    /// <summary>A day's hours as one line; null when unknown.</summary>
    public static string? DayHours(SwoovrPlaceDayHours? day, CultureInfo culture) => day?.State switch
    {
        "closed" => "Closed",
        "open-24h" => "Open 24 hours",
        "open" when day.Intervals is { Count: > 0 } list => string.Join(", ", list.Select(i => Interval(i, culture))),
        _ => null,
    };

    /// <summary>The weekly lines in the culture's order; unknown days say so. Null when no day is known.</summary>
    public static IReadOnlyList<(DayOfWeek Day, string Name, string Hours)>? WeekLines(SwoovrPlaceHours? hours, CultureInfo culture)
    {
        if (hours?.Days is not { Count: > 0 } days) return null;
        return Week(culture).Select(day => (day, DayName(day, culture), DayHours(days.FirstOrDefault(d => Day(d.Day) == day), culture) ?? "Not known")).ToList();
    }

    /// <summary>"Today (Friday): 12:00 – 02:00 (next day)", with a late opening from the day before when it is still running.</summary>
    public static string? Today(SwoovrPlaceToday? today, CultureInfo culture)
    {
        if (today is null || Day(today.Hours.Day) is not { } day || DayHours(today.Hours, culture) is not { } hours) return null;
        var text = $"Today ({DayName(day, culture)}): {hours}";
        if (today.FromYesterday is { } late) text += $". Still open until {Time(late.Closes, culture)} from {DayName((DayOfWeek)(((int)day + 6) % 7), culture)}";
        return text + ".";
    }

    /// <summary>A phone number as shown: "+61 8 8212 5511", with an extension; the number as entered when it couldn't be read.</summary>
    public static string? Phone(string? entered, SwoovrPlacePhone? parts) =>
        parts is null ? entered : string.Join(" ", new[] { parts.CountryCallingCode, parts.AreaCode, parts.Subscriber }.Where(s => !string.IsNullOrEmpty(s)))
            + (parts.Extension is { } ext ? $" ext. {ext}" : "");

    /// <summary>The tel: link for the number (E.164, then the extension); none when it couldn't be read.</summary>
    public static string? PhoneLink(SwoovrPlacePhone? parts) => parts is null ? null : "tel:" + parts.E164 + (parts.Extension is { } ext ? ";ext=" + ext : "");

    /// <summary>Admin editor: intervals as typed, "12:00-02:00, 18:00-23:00" (24-hour; the close may be 24:00).</summary>
    public static string FormatIntervals(IReadOnlyList<SwoovrPlaceInterval>? intervals) =>
        intervals is null ? "" : string.Join(", ", intervals.Select(i => $"{i.Opens}-{i.Closes}"));

    /// <summary>
    /// Admin editor: reads "12:00-02:00, 18:00-23:30" (24-hour, "-" or "–", "9" or "9:30" also fine). A close at or before the
    /// open is the next day; 24:00 is midnight. Null with a reason when it can't be read.
    /// </summary>
    public static List<SwoovrPlaceInterval>? ParseIntervals(string? text, out string? problem)
    {
        problem = null;
        var list = new List<SwoovrPlaceInterval>();
        foreach (var part in (text ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var ends = part.Replace('–', '-').Replace('—', '-').Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length != 2 || Clock(ends[0]) is not { } opens || Clock(ends[1]) is not { } closes || opens == 1440)
            {
                problem = $"Write times like 12:00-02:00, separated by commas (\"{part}\" can't be read).";
                return null;
            }
            var nextDay = closes <= opens || closes == 1440;
            list.Add(new(Text(opens), Text(closes % 1440), nextDay));
        }
        if (list.Count == 0) problem = "Give the opening times, like 12:00-22:00.";
        return problem is null ? list : null;
    }

    static int? Clock(string value)
    {
        var parts = value.Split(':');
        if (parts.Length is < 1 or > 2 || !parts.All(p => p.Length is > 0 and <= 2 && p.All(char.IsAsciiDigit))) return null;
        var (hours, minutes) = (int.Parse(parts[0], CultureInfo.InvariantCulture), parts.Length == 2 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 0);
        if (parts.Length == 2 && parts[1].Length != 2) return null;
        return hours * 60 + minutes is var total && minutes < 60 && (hours < 24 || total == 1440) ? total : null;
    }

    static string Text(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    /// <summary>
    /// Admin editor: the week from its form fields (<c>hours-monday-state</c>: blank (not known), closed, open-24h, open or same;
    /// <c>hours-monday-times</c>). "same" copies the day above it. Null hours (with no problem) when every day is unknown.
    /// </summary>
    public static (SwoovrPlaceHours Hours, string? Problem) ReadEditor(Func<string, string?> field)
    {
        var days = new List<SwoovrPlaceDayHours>();
        SwoovrPlaceDayHours? previous = null;
        var previousKnown = false;
        foreach (var day in EditorWeek)
        {
            var name = Wire(day);
            var state = field($"hours-{name}-state")?.Trim() ?? "";
            SwoovrPlaceDayHours? current;
            switch (state)
            {
                case "": current = null; break;
                case "same":
                    if (day == EditorWeek[0]) return (new([]), "Monday has no day above it to copy.");
                    current = previousKnown && previous is not null ? previous with { Day = name } : null;
                    break;
                case "closed" or "open-24h": current = new(name, state); break;
                case "open":
                    var intervals = ParseIntervals(field($"hours-{name}-times"), out var problem);
                    if (intervals is null) return (new([]), $"{day}: {problem}");
                    current = new(name, "open", intervals);
                    break;
                default: return (new([]), $"Choose how {day} is open.");
            }
            if (current is not null) days.Add(current);
            (previous, previousKnown) = (current, current is not null);
        }
        return (new(days), null);
    }
}
