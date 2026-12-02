using System.Globalization;
using Swoovr.Api.Places;
using Swoovr.Client;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

// D528 (issue 823): a place's weekly hours (overnight, several openings, 24 hours, closed vs unknown), the venue's time zone
// (DST, never the viewer's), today's hours on the venue's own date, the price level ($–$$$$, unknown never free), the Admin
// editor's text and the member card's localised lines. 2KW is the owner's fixture: Sun–Thu 12:00–midnight, Fri–Sat
// 12:00–02:00 the next day. Fictional data only.
static class PlaceDetailsChecks
{
    static TimeOnly T(string hhmm) => TimeOnly.ParseExact(hhmm, "HH:mm", CultureInfo.InvariantCulture);
    static PlaceDayHours Open(DayOfWeek day, params (string Opens, string Closes, bool NextDay)[] times) =>
        new(day, PlaceDayState.Open, times.Select(t => new PlaceInterval(T(t.Opens), T(t.Closes), t.NextDay)).ToList());

    public static PlaceOpeningHours TwoKw() => new(
    [
        Open(DayOfWeek.Sunday, ("12:00", "00:00", true)), Open(DayOfWeek.Monday, ("12:00", "00:00", true)), Open(DayOfWeek.Tuesday, ("12:00", "00:00", true)),
        Open(DayOfWeek.Wednesday, ("12:00", "00:00", true)), Open(DayOfWeek.Thursday, ("12:00", "00:00", true)),
        Open(DayOfWeek.Friday, ("12:00", "02:00", true)), Open(DayOfWeek.Saturday, ("12:00", "02:00", true)),
    ]);

    public static void Run()
    {
        var count = 0;
        void Check(bool value, string label) { if (!value) throw new Exception("Place details: " + label); count++; }
        var adelaide = "Australia/Adelaide";

        // Hours policy.
        Check(PlaceDetailsPolicy.HoursProblem(TwoKw()) is null, "2KW hours are valid");
        Check(PlaceDetailsPolicy.HoursProblem(null) is null && PlaceDetailsPolicy.HoursProblem(new([])) is null, "no hours (unknown) is valid");
        var split = new PlaceOpeningHours([Open(DayOfWeek.Monday, ("07:00", "11:00", false), ("17:00", "23:00", false))]);
        Check(PlaceDetailsPolicy.HoursProblem(split) is null, "several openings a day");
        Check(PlaceDetailsPolicy.HoursProblem(new([Open(DayOfWeek.Monday, ("17:00", "23:00", false), ("07:00", "11:00", false))])) is not null, "openings in order");
        Check(PlaceDetailsPolicy.HoursProblem(new([Open(DayOfWeek.Monday, ("07:00", "12:00", false), ("11:00", "14:00", false))])) is not null, "no overlaps");
        Check(PlaceDetailsPolicy.HoursProblem(new([Open(DayOfWeek.Monday, ("18:00", "02:00", false))])) is not null, "closing before opening must be marked next day");
        Check(PlaceDetailsPolicy.HoursProblem(new([Open(DayOfWeek.Monday, ("18:00", "19:00", true))])) is not null, "next day can't run past 24 hours");
        Check(PlaceDetailsPolicy.HoursProblem(new([Open(DayOfWeek.Monday, ("10:00", "01:00", true), ("20:00", "22:00", false))])) is not null, "only the last opening runs overnight");
        Check(PlaceDetailsPolicy.HoursProblem(new([Open(DayOfWeek.Monday)])) is not null, "open needs times");
        Check(PlaceDetailsPolicy.HoursProblem(new([new(DayOfWeek.Monday, PlaceDayState.Closed, [new(T("09:00"), T("17:00"))])])) is not null, "closed has no times");
        Check(PlaceDetailsPolicy.HoursProblem(new([new(DayOfWeek.Monday, PlaceDayState.Open24Hours)])) is null, "open 24 hours");
        Check(PlaceDetailsPolicy.HoursProblem(new([new(DayOfWeek.Monday, PlaceDayState.Closed), new(DayOfWeek.Monday, PlaceDayState.Open24Hours)])) is not null, "each day once");
        Check(PlaceDetailsPolicy.HoursProblem(new([Open(DayOfWeek.Friday, ("12:00", "02:00", true)), Open(DayOfWeek.Saturday, ("01:00", "05:00", false))])) is not null,
            "an overnight opening can't run into the next day's hours");
        Check(PlaceDetailsPolicy.HoursProblem(new([Open(DayOfWeek.Saturday, ("12:00", "02:00", true)), new(DayOfWeek.Sunday, PlaceDayState.Open24Hours)])) is not null,
            "Saturday night runs into Sunday's 24 hours (the week wraps)");
        // PR 869 review: closing at midnight takes nothing from the next day.
        Check(PlaceDetailsPolicy.HoursProblem(new([Open(DayOfWeek.Friday, ("12:00", "00:00", true)), new(DayOfWeek.Saturday, PlaceDayState.Open24Hours)])) is null,
            "closing at midnight, then open 24 hours");
        Check(PlaceDetailsPolicy.HoursProblem(new([Open(DayOfWeek.Saturday, ("18:00", "00:00", true)), new(DayOfWeek.Sunday, PlaceDayState.Open24Hours)])) is null,
            "closing at midnight, then open 24 hours (the week wraps)");
        Check(PlaceDetailsPolicy.HoursProblem(new([Open(DayOfWeek.Friday, ("12:00", "00:00", true)), Open(DayOfWeek.Saturday, ("00:00", "03:00", false))])) is null,
            "closing at midnight, then opening at midnight");
        Check(PlaceDetailsPolicy.HoursProblem(new([Open(DayOfWeek.Friday, ("12:00", "00:01", true)), new(DayOfWeek.Saturday, PlaceDayState.Open24Hours)])) is not null,
            "a minute past midnight still runs into a 24-hour day");
        Check(PlaceDetailsPolicy.HoursProblem(new(Enumerable.Range(0, 1).Select(_ => Open(DayOfWeek.Monday, Enumerable.Range(0, 7).Select(i => ($"{i * 2:00}:00", $"{i * 2:00}:30", false)).ToArray())).ToList())) is not null,
            "at most six openings a day");

        // Open at a local time: overnight counts the next morning; closed is not unknown.
        var twoKw = TwoKw();
        Check(PlaceDetailsPolicy.OpenAt(twoKw, new DateTime(2026, 12, 5, 1, 30, 0)) == true, "2KW: Saturday 01:30 is Friday night, open");
        Check(PlaceDetailsPolicy.OpenAt(twoKw, new DateTime(2026, 12, 5, 2, 0, 0)) == false, "2KW: Saturday 02:00 closed");
        Check(PlaceDetailsPolicy.OpenAt(twoKw, new DateTime(2026, 12, 4, 0, 30, 0)) == false, "2KW: Friday 00:30 closed (Thursday shut at midnight)");
        Check(PlaceDetailsPolicy.OpenAt(twoKw, new DateTime(2026, 12, 4, 23, 59, 0)) == true, "2KW: Friday 23:59 open");
        Check(PlaceDetailsPolicy.OpenAt(split, new DateTime(2026, 12, 7, 14, 0, 0)) == false && PlaceDetailsPolicy.OpenAt(split, new DateTime(2026, 12, 7, 18, 0, 0)) == true, "between and inside two openings");
        Check(PlaceDetailsPolicy.OpenAt(split, new DateTime(2026, 12, 8, 12, 0, 0)) is null, "an unknown day is unknown, never closed");
        Check(PlaceDetailsPolicy.OpenAt(new([new(DayOfWeek.Tuesday, PlaceDayState.Closed)]), new DateTime(2026, 12, 8, 12, 0, 0)) == false, "a closed day is closed");
        Check(PlaceDetailsPolicy.OpenAt(new([new(DayOfWeek.Tuesday, PlaceDayState.Open24Hours)]), new DateTime(2026, 12, 8, 3, 0, 0)) == true, "24 hours");

        // Time zones: IANA only; never a fixed offset or Etc zone.
        Check(PlaceDetailsPolicy.ValidTimeZone(adelaide) && PlaceDetailsPolicy.ValidTimeZone("America/New_York") && PlaceDetailsPolicy.ValidTimeZone("Asia/Tokyo"), "IANA zones");
        foreach (var bad in new[] { null, "", "UTC", "Etc/GMT-10", "+10:30", "AUS Central Standard Time", "Australia/Nowhere", "australia/adelaide", " Australia/Adelaide" })
            Check(!PlaceDetailsPolicy.ValidTimeZone(bad), $"not a venue zone: '{bad}'");

        // Today on the venue's date, never the viewer's; DST either side (Adelaide ends 5 April 2026 03:00, New York starts 8 March 2026 02:00).
        var friUtc = new DateTimeOffset(2026, 12, 4, 20, 0, 0, TimeSpan.Zero); // Saturday 06:30 in Adelaide, Friday 12:00 in Los Angeles
        Check(PlaceDetailsPolicy.Today(twoKw, adelaide, friUtc) is { Date: var d1, Hours.Day: DayOfWeek.Saturday, FromYesterday: null } && d1 == new DateOnly(2026, 12, 5), "today is the venue's date");
        Check(PlaceDetailsPolicy.Today(twoKw, "America/Los_Angeles", friUtc)?.Hours.Day == DayOfWeek.Friday, "another venue zone gives its own date");
        Check(PlaceDetailsPolicy.Today(twoKw, null, friUtc) is null && PlaceDetailsPolicy.Today(twoKw, "UTC", friUtc) is null, "no reliable zone, no today");
        Check(PlaceDetailsPolicy.Today(new([Open(DayOfWeek.Monday, ("09:00", "17:00", false))]), adelaide, friUtc) is null, "today's hours unknown, no today");
        Check(PlaceDetailsPolicy.Today(twoKw, adelaide, new DateTimeOffset(2026, 4, 4, 15, 0, 0, TimeSpan.Zero)) is { Hours.Day: DayOfWeek.Sunday, FromYesterday.Closes: var c } && c == T("02:00"),
            "Adelaide 01:30 Sunday (daylight time): Saturday night still running");
        Check(PlaceDetailsPolicy.Today(twoKw, adelaide, new DateTimeOffset(2026, 4, 4, 17, 0, 0, TimeSpan.Zero)) is { Hours.Day: DayOfWeek.Sunday, FromYesterday: null },
            "Adelaide 02:30 Sunday after daylight time ends: Saturday night is over");
        var late = new PlaceOpeningHours([Open(DayOfWeek.Saturday, ("22:00", "03:00", true)), new(DayOfWeek.Sunday, PlaceDayState.Closed)]);
        Check(PlaceDetailsPolicy.Today(late, adelaide, new DateTimeOffset(2026, 4, 4, 16, 15, 0, TimeSpan.Zero)) is { FromYesterday: not null }
            && PlaceDetailsPolicy.Today(late, adelaide, new DateTimeOffset(2026, 4, 4, 16, 45, 0, TimeSpan.Zero)) is { FromYesterday: not null }
            && PlaceDetailsPolicy.Today(late, adelaide, new DateTimeOffset(2026, 4, 4, 17, 45, 0, TimeSpan.Zero)) is { FromYesterday: null },
            "Adelaide's repeated hour: 02:45 daylight time and 02:15 standard time are both before 03:00 local; 03:15 is after");
        Check(PlaceDetailsPolicy.Today(twoKw, "America/New_York", new DateTimeOffset(2026, 3, 8, 6, 30, 0, TimeSpan.Zero)) is { Hours.Day: DayOfWeek.Sunday, FromYesterday: not null },
            "New York 01:30 Sunday (standard time): Saturday night still running");
        Check(PlaceDetailsPolicy.Today(twoKw, "America/New_York", new DateTimeOffset(2026, 3, 8, 7, 30, 0, TimeSpan.Zero)) is { Hours.Day: DayOfWeek.Sunday, FromYesterday: null },
            "New York 03:30 Sunday (daylight time): closed at 02:00");

        // Price levels: wire round trip; unknown is no value, never free.
        foreach (var level in Enum.GetValues<SwoovrPlacePriceLevel>())
            Check(PlaceDetailsPolicy.TryPriceLevel(PlaceDetailsPolicy.Wire(level), out var back) && back == level, $"{level} round-trips");
        Check(PlaceDetailsPolicy.TryPriceLevel("unknown", out var unknown) && unknown is null && PlaceDetailsPolicy.Wire((SwoovrPlacePriceLevel?)null) == "unknown", "unknown is null");
        Check(!PlaceDetailsPolicy.TryPriceLevel("cheap", out _) && !PlaceDetailsPolicy.TryPriceLevel("2", out _), "only the known levels");
        Check(PlaceDetailsText.Price("unknown") is null && PlaceDetailsText.Price(null) is null, "unknown is never shown");
        Check(PlaceDetailsText.Price("free")?.Symbol == "Free" && PlaceDetailsText.Price("inexpensive")?.Symbol == "$" && PlaceDetailsText.Price("moderate")?.Symbol == "$$"
            && PlaceDetailsText.Price("expensive")?.Symbol == "$$$" && PlaceDetailsText.Price("very-expensive") is { Symbol: "$$$$", Label: "Very expensive, 4 of 4" }, "$ to $$$$, a relative level");

        // Wire mapping round trip (2KW), and refusal of a bad wire shape.
        var wire = SwoovrPlaceDetailsMapping.Wire(twoKw)!;
        Check(wire.Days.Single(d => d.Day == "friday") is { State: "open", Intervals: [{ Opens: "12:00", Closes: "02:00", NextDay: true }] }, "2KW Friday on the wire");
        Check(SwoovrPlaceDetailsMapping.Hours(wire) is { Problem: null, Hours: { } back2 } && PlaceHoursJson.Write(back2) == PlaceHoursJson.Write(twoKw), "wire round trip");
        Check(SwoovrPlaceDetailsMapping.Hours(new([new("funday", "open", [new("12:00", "14:00")])])).Problem is not null, "unknown day name refused");
        Check(SwoovrPlaceDetailsMapping.Hours(new([new("monday", "open", [new("12", "14:00")])])).Problem is not null, "times are HH:mm");
        Check(SwoovrPlaceDetailsMapping.Hours(new([new("monday", "sometimes")])).Problem is not null, "unknown state refused");
        Check(SwoovrPlaceDetailsMapping.Hours(new([new("1", "closed")])).Problem is not null, "days by name, not number");
        Check(PlaceHoursJson.Write(twoKw).Contains("\"friday\"") && PlaceHoursJson.Write(twoKw).Contains("\"nextDay\":true"), "stored by name");

        // Admin editor text.
        Check(PlaceDetailsText.ParseIntervals("12:00-02:00", out _) is [{ Opens: "12:00", Closes: "02:00", NextDay: true }], "overnight from text");
        Check(PlaceDetailsText.ParseIntervals("12:00–24:00", out _) is [{ Closes: "00:00", NextDay: true }] && PlaceDetailsText.ParseIntervals("12-00", out _) is [{ Closes: "00:00", NextDay: true }], "midnight");
        Check(PlaceDetailsText.ParseIntervals("7-11, 17:00-23:30", out _) is [{ Opens: "07:00", Closes: "11:00", NextDay: false }, { Opens: "17:00", Closes: "23:30" }], "two openings");
        Check(PlaceDetailsText.ParseIntervals("noon-late", out var why) is null && why is not null && PlaceDetailsText.ParseIntervals("", out _) is null
            && PlaceDetailsText.ParseIntervals("25:00-26:00", out _) is null && PlaceDetailsText.ParseIntervals("9:5-10", out _) is null, "bad text refused");
        Check(PlaceDetailsText.FormatIntervals(PlaceDetailsText.ParseIntervals("12:00-02:00, 18:00-19:00", out _)) == "12:00-02:00, 18:00-19:00", "text round trip");
        var form = new Dictionary<string, string>
        {
            ["hours-monday-state"] = "open", ["hours-monday-times"] = "12:00-00:00", ["hours-tuesday-state"] = "same", ["hours-wednesday-state"] = "same",
            ["hours-thursday-state"] = "closed", ["hours-friday-state"] = "open", ["hours-friday-times"] = "12:00-02:00", ["hours-saturday-state"] = "open-24h", ["hours-sunday-state"] = "",
        };
        var (edited, editProblem) = PlaceDetailsText.ReadEditor(k => form.GetValueOrDefault(k));
        Check(editProblem is null && edited.Days.Count == 6 && edited.Days.Single(d => d.Day == "wednesday") is { State: "open", Intervals: [{ Closes: "00:00", NextDay: true }] }
            && edited.Days.All(d => d.Day != "sunday"), "editor: copy day above, closed, 24 hours, unknown left out");
        Check(PlaceDetailsText.ReadEditor(k => k == "hours-monday-state" ? "same" : null).Problem is not null, "Monday has nothing above to copy");
        Check(PlaceDetailsText.ReadEditor(k => k == "hours-tuesday-state" ? "open" : k == "hours-tuesday-times" ? "late" : null).Problem is not null, "editor refuses unreadable times");
        Check(PlaceDetailsText.ReadEditor(_ => null) is { Problem: null, Hours.Days.Count: 0 }, "editor: all unknown clears");

        // Member card lines, localised (day names, week order and time format follow the reader's culture).
        var au = CultureInfo.GetCultureInfo("en-AU"); var us = CultureInfo.GetCultureInfo("en-US"); var de = CultureInfo.GetCultureInfo("de-DE");
        var week = PlaceDetailsText.WeekLines(wire, au)!;
        Check(week[0].Day == DayOfWeek.Monday && PlaceDetailsText.WeekLines(wire, us)![0].Day == DayOfWeek.Sunday, "week starts on the culture's first day");
        Check(week.Single(l => l.Day == DayOfWeek.Friday).Hours.Contains("(next day)") && week.Single(l => l.Day == DayOfWeek.Monday).Hours.EndsWith("midnight"), "overnight and midnight read clearly");
        Check(PlaceDetailsText.WeekLines(wire, de)![0].Name == "Montag" && PlaceDetailsText.Interval(new("14:00", "17:30"), de) == "14:00 – 17:30", "German day names and 24-hour times");
        Check(PlaceDetailsText.Interval(new("14:00", "17:30"), us).Contains("PM"), "US 12-hour times");
        Check(PlaceDetailsText.WeekLines(new([new("monday", "closed")]), au)!.Count(l => l.Hours == "Not known") == 6, "unknown days say so, never closed");
        Check(PlaceDetailsText.WeekLines(null, au) is null && PlaceDetailsText.WeekLines(new([]), au) is null, "no hours, no section");
        var todayWire = new SwoovrPlaceToday("2026-12-05", wire.Days.Single(d => d.Day == "saturday"), new("12:00", "02:00", true));
        Check(PlaceDetailsText.Today(todayWire, au) is { } line && line.StartsWith("Today (Saturday):") && line.Contains("from Friday"), "today with the late opening from the day before");
        Check(PlaceDetailsText.Phone("+61 8 8212 5511", new("+61882125511", "+61", "8", "8212 5511", null)) == "+61 8 8212 5511"
            && PlaceDetailsText.PhoneLink(new("+12125550100", "+1", "212", "555-0100", "12")) == "tel:+12125550100;ext=12", "phone shown from its parts");
        Check(PlaceDetailsText.Phone("0000", null) == "0000" && PlaceDetailsText.PhoneLink(null) is null, "an unreadable number is shown as entered, with no link");

        Console.WriteLine($"PASS: place details (D528, issue 823), {count} checks.");
    }
}
