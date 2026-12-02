using Swoovr.Client;
using Swoovr.Contracts;
using Swoovr.Domain;

/// <summary>
/// D526 (Q210 A, #59): the "Available for…" end-time rules: each choice, on a weekday and at the weekend, in a trip's time
/// zone, across daylight-saving changes (a gap at midnight, clocks going back), an unknown zone, the wire values and labels,
/// and the reader's wording.
/// </summary>
static class AvailabilityChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Availability check failed: " + what); checks++; }
        DateTimeOffset At(string s) => DateTimeOffset.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
        const string adelaide = "Australia/Adelaide", london = "Europe/London", santiago = "America/Santiago";
        DateTimeOffset Ends(AvailabilityChoice choice, string zone, string now) => AvailabilityPolicy.EndsAt(choice, zone, At(now));

        // Two hours: two hours from now, whatever the zone.
        Expect(Ends(AvailabilityChoice.TwoHours, adelaide, "2026-12-02T03:00:00Z") == At("2026-12-02T05:00:00Z"), "two hours");
        Expect(Ends(AvailabilityChoice.TwoHours, london, "2026-10-25T00:30:00Z") == At("2026-10-25T02:30:00Z"), "two hours across a clock change is still two hours");

        // Until midnight: the next 00:00 local. Wednesday 13:30 in Adelaide (ACDT, +10:30).
        Expect(Ends(AvailabilityChoice.UntilMidnight, adelaide, "2026-12-02T03:00:00Z") == At("2026-12-02T13:30:00Z"), "until midnight, weekday");
        Expect(Ends(AvailabilityChoice.UntilMidnight, adelaide, "2026-12-05T03:00:00Z") == At("2026-12-05T13:30:00Z"), "until midnight, Saturday");
        Expect(Ends(AvailabilityChoice.UntilMidnight, adelaide, "2026-12-02T13:29:00Z") == At("2026-12-02T13:30:00Z"), "a minute before midnight ends at midnight");
        Expect(Ends(AvailabilityChoice.UntilMidnight, adelaide, "2026-12-02T13:30:00Z") == At("2026-12-03T13:30:00Z"), "at midnight: the next one");

        // This weekend: Sunday 23:59:59 local. Monday to Friday means the coming weekend; Saturday and Sunday this one.
        Expect(Ends(AvailabilityChoice.ThisWeekend, adelaide, "2026-12-02T03:00:00Z") == At("2026-12-06T13:29:59Z"), "this weekend from Wednesday");
        Expect(Ends(AvailabilityChoice.ThisWeekend, adelaide, "2026-11-30T03:00:00Z") == At("2026-12-06T13:29:59Z"), "this weekend from Monday: the coming one");
        Expect(Ends(AvailabilityChoice.ThisWeekend, adelaide, "2026-12-04T12:00:00Z") == At("2026-12-06T13:29:59Z"), "this weekend from Friday night");
        Expect(Ends(AvailabilityChoice.ThisWeekend, adelaide, "2026-12-05T03:00:00Z") == At("2026-12-06T13:29:59Z"), "this weekend from Saturday");
        Expect(Ends(AvailabilityChoice.ThisWeekend, adelaide, "2026-12-06T03:00:00Z") == At("2026-12-06T13:29:59Z"), "this weekend from Sunday: today");
        Expect(Ends(AvailabilityChoice.ThisWeekend, adelaide, "2026-12-06T13:30:00Z") == At("2026-12-13T13:29:59Z"), "Monday 00:00 local: the coming weekend");
        // The local day decides, not UTC's: 14:00Z Saturday is already Sunday in Adelaide.
        Expect(Ends(AvailabilityChoice.ThisWeekend, adelaide, "2026-12-05T14:00:00Z") == At("2026-12-06T13:29:59Z"), "local Sunday while UTC is Saturday");

        // Daylight saving. London's clocks go back on Sunday 25 October 2026 (BST to GMT): the weekend ends at 23:59:59 GMT.
        Expect(Ends(AvailabilityChoice.ThisWeekend, london, "2026-10-23T12:00:00Z") == At("2026-10-25T23:59:59Z"), "a weekend with a clock change ends at local Sunday 23:59:59");
        // They go forward on Sunday 29 March 2026 at 01:00 GMT: Saturday night's midnight is still GMT.
        Expect(Ends(AvailabilityChoice.UntilMidnight, london, "2026-03-28T22:00:00Z") == At("2026-03-29T00:00:00Z"), "midnight before a spring change");
        Expect(Ends(AvailabilityChoice.UntilMidnight, london, "2026-03-29T12:00:00Z") == At("2026-03-29T23:00:00Z"), "midnight after a spring change (BST)");
        // Santiago's clocks go forward at midnight (00:00 doesn't exist that night): the status ends when the day starts.
        var chile = AvailabilityPolicy.Find(santiago)!;
        Expect(chile.IsInvalidTime(new DateTime(2026, 9, 6, 0, 0, 0)), "fixture: Santiago skips 00:00 on 6 September 2026");
        Expect(Ends(AvailabilityChoice.UntilMidnight, santiago, "2026-09-05T23:00:00Z") == At("2026-09-06T04:00:00Z"), "a midnight in a gap moves to the first time that exists");
        // And go back at midnight on 5 April 2026 (Saturday 23:00–23:59 happens twice): a wall time that happens twice
        // takes the first for midnight and the second for the end of Sunday.
        Expect(chile.IsAmbiguousTime(new DateTime(2026, 4, 4, 23, 30, 0)), "fixture: Santiago repeats Saturday 23:30 on 4 April 2026");
        Expect(AvailabilityPolicy.ToUtc(new DateTime(2026, 4, 4, 23, 30, 0), chile, latest: false) == At("2026-04-05T02:30:00Z"), "the first of a repeated time");
        Expect(AvailabilityPolicy.ToUtc(new DateTime(2026, 4, 4, 23, 30, 0), chile, latest: true) == At("2026-04-05T03:30:00Z"), "the second of a repeated time");
        Expect(Ends(AvailabilityChoice.UntilMidnight, santiago, "2026-04-04T20:00:00Z") == At("2026-04-05T04:00:00Z"), "midnight as the clocks go back: once the repeated hour is over");

        // Unknown or missing zones count as UTC.
        Expect(Ends(AvailabilityChoice.UntilMidnight, "Not/AZone", "2026-12-02T03:00:00Z") == At("2026-12-03T00:00:00Z"), "an unknown zone is UTC");
        Expect(Ends(AvailabilityChoice.ThisWeekend, "UTC", "2026-12-02T03:00:00Z") == At("2026-12-06T23:59:59Z"), "UTC weekend");
        Expect(AvailabilityPolicy.ZoneFor("", "  ") == "UTC", "blank zones fall back to UTC");

        // Wire values, labels and activity.
        foreach (var choice in Enum.GetValues<AvailabilityChoice>())
            Expect(AvailabilityPolicy.Parse(AvailabilityPolicy.Wire(choice)) == choice, "wire round trip " + choice);
        Expect(AvailabilityPolicy.Parse("TwoHours") is null && AvailabilityPolicy.Parse(null) is null && AvailabilityPolicy.Parse("2") is null, "only the wire values parse");
        Expect(AvailabilityPolicy.Label(AvailabilityChoice.TwoHours) == "Available for 2 hours" && AvailabilityPolicy.Label(AvailabilityChoice.UntilMidnight) == "Available until midnight"
            && AvailabilityPolicy.Label(AvailabilityChoice.ThisWeekend) == "Available this weekend", "labels");
        var now = At("2026-12-02T03:00:00Z");
        Expect(AvailabilityPolicy.Active(new MemberAvailability { Until = now.AddSeconds(1) }, now) && !AvailabilityPolicy.Active(new MemberAvailability { Until = now }, now)
            && !AvailabilityPolicy.Active(null, now), "active strictly before its end");

        // The reader's wording, in their own zone (here Adelaide: 13:30 on Wednesday).
        var zone = AvailabilityPolicy.Find(adelaide)!;
        Expect(MemberText.Available(new AvailableView("two-hours", "Available for 2 hours", now.AddHours(2)), now, zone) == "Available until 3:30 pm", "ends today");
        Expect(MemberText.Available(new AvailableView("until-midnight", "Available until midnight", At("2026-12-02T13:30:00Z")), now, zone) == "Available until midnight", "ends at the coming midnight");
        Expect(MemberText.Available(new AvailableView("this-weekend", "Available this weekend", At("2026-12-06T13:29:59Z")), now, zone) == "Available until Sun 11:59 pm", "ends another day");
        Expect(MemberText.Available(new AvailableView("two-hours", "Available for 2 hours", now), now, zone) is null && MemberText.Available(null, now, zone) is null, "nothing once ended");

        Console.WriteLine($"PASS: {checks} Available for… cases (each choice weekday and weekend, trip and home zones, daylight-saving gaps and repeats, UTC fallback, wording).");
    }
}
