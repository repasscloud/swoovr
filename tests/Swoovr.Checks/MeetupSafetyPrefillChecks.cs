using Swoovr.Client;
using Swoovr.Contracts;
using Swoovr.Domain;

// D488 (DEFAULT, issue 711): an accepted, upcoming meet-up fills in I'm meeting someone for its two members only.
static class MeetupSafetyPrefillChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(bool value, string label) { if (!value) throw new Exception(label); count++; }
        var now = new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);
        Guid me = Guid.NewGuid(), them = Guid.NewGuid(), outsider = Guid.NewGuid();
        Meetup Row(MeetupStatus status, DateTimeOffset at) => new() { Id = Guid.NewGuid(), ProposerAccountId = them, RecipientAccountId = me, Venue = "Fictional Cafe, Norwood", StartsAt = at, DurationMinutes = 90, Status = status };
        var ahead = now.AddDays(2);

        // Who may fill the form from it (the API answers 404 to everyone else).
        Check(MeetupPolicy.MayPrefillSafety(Row(MeetupStatus.Accepted, ahead), me, now), "recipient of an accepted meet-up");
        Check(MeetupPolicy.MayPrefillSafety(Row(MeetupStatus.Accepted, ahead), them, now), "proposer of an accepted meet-up");
        Check(!MeetupPolicy.MayPrefillSafety(Row(MeetupStatus.Accepted, ahead), outsider, now), "not a party: refused");
        foreach (var status in new[] { MeetupStatus.Pending, MeetupStatus.Declined, MeetupStatus.Withdrawn, MeetupStatus.Cancelled, MeetupStatus.Superseded })
            Check(!MeetupPolicy.MayPrefillSafety(Row(status, ahead), me, now), $"{status} never fills the form");
        Check(!MeetupPolicy.MayPrefillSafety(Row(MeetupStatus.Accepted, now.AddMinutes(-1)), me, now), "a past meet-up never fills the form");

        // The times in the member's zone: start, start + length; the place as given.
        MeetupView View(string state, DateTimeOffset at, int? minutes, string venue = "Fictional Cafe, Norwood") =>
            new(Guid.NewGuid(), Guid.NewGuid(), "dating", "coffee", "Coffee", venue, at, minutes, null, state, false, false, false, false, false, true);
        var at = new DateTimeOffset(2026, 12, 2, 0, 30, 0, TimeSpan.Zero); // 11:00 in Adelaide (ACDT, +10:30)
        var fill = MeetingSafetyText.Prefill(View("accepted", at, 90), "Australia/Adelaide", now);
        // D491 (issue 712): a Swoovr place fills in its name and full address; the calendar file has both.
        var placed = View("accepted", at, 90, "Fictional Grounds") with { Address = "7 Fictional St, Adelaide SA 5000, Australia", PlaceId = Guid.NewGuid() };
        Check(MeetingSafetyText.Prefill(placed, "Australia/Adelaide", now)?.Place == "Fictional Grounds, 7 Fictional St, Adelaide SA 5000, Australia", "a Swoovr place pre-fills name and address");
        Check(MeetupText.Calendar(placed, null, now).Contains("LOCATION:Fictional Grounds\\, 7 Fictional St\\, Adelaide SA 5000\\, Australia\r\n"), "the calendar file has the full address");
        Check(MeetupText.Where(View("accepted", at, 90)) == "Fictional Cafe, Norwood", "free text stays as typed");
        var longPlace = placed with { Address = new string('x', 300) };
        Check(MeetingSafetyText.Prefill(longPlace, "Australia/Adelaide", now)?.Place?.Length == MeetingSafetyText.PlaceMax, "a long address is cut to the form's limit");
        Check(MeetingSafetyText.Prefill(placed with { Venue = MeetingSafetyText.RemovedVenue }, "Australia/Adelaide", now)?.Place == "", "a removed place fills nothing in");
        Check(fill is { Start: "2026-12-02T11:00", End: "2026-12-02T12:30", Place: "Fictional Cafe, Norwood" }, $"accepted meet-up in the member's zone: {fill}");
        fill = MeetingSafetyText.Prefill(View("accepted", at, 60), "UTC", now);
        Check(fill is { Start: "2026-12-02T00:30", End: "2026-12-02T01:30" }, $"same meet-up in UTC: {fill}");
        fill = MeetingSafetyText.Prefill(View("accepted", at, null), "UTC", now);
        Check(fill?.End == "2026-12-02T02:30", "no length: the form's usual two hours");
        // A daylight-saving change inside the meet-up: the end is its real end, in local time.
        var dst = new DateTimeOffset(2027, 4, 3, 15, 0, 0, TimeSpan.Zero); // 01:30 ACDT; clocks go back at 03:00 ACDT
        var nearDst = new DateTimeOffset(2027, 3, 25, 0, 0, 0, TimeSpan.Zero);
        fill = MeetingSafetyText.Prefill(View("accepted", dst, 240), "Australia/Adelaide", nearDst);
        Check(fill is { Start: "2027-04-04T01:30", End: "2027-04-04T04:30" }, $"across the daylight-saving change: {fill}");
        // PR 730 review: a 60-minute meet-up at 01:30 ACDT ends at 02:30, a local time that occurs twice. Left unchanged, the
        // prefilled fields keep the meet-up's exact instants; typed by hand, the repeated time is still refused.
        fill = MeetingSafetyText.Prefill(View("accepted", dst, 60), "Australia/Adelaide", nearDst);
        Check(fill is { Start: "2027-04-04T01:30", End: "2027-04-04T02:30" }, $"ends in the repeated hour: {fill}");
        Check(!MeetingSafetyText.TryUtc("2027-04-04T02:30", "Australia/Adelaide", out _), "a repeated local time alone is ambiguous");
        Check(MeetingSafetyText.TryUtc(fill!.End, "Australia/Adelaide", fill, PrefillField.End, out var endUtc) && endUtc == dst.AddMinutes(60), $"unchanged prefilled end keeps its instant: {endUtc:o}");
        Check(MeetingSafetyText.TryUtc(fill.Start, "Australia/Adelaide", fill, PrefillField.Start, out var startUtc) && startUtc == dst, "unchanged prefilled start keeps its instant");
        Check(MeetingSafetyText.TryUtc(fill.End, "UTC", fill, PrefillField.End, out var otherZone) && otherZone == new DateTimeOffset(2027, 4, 4, 2, 30, 0, TimeSpan.Zero), "another zone reads the text in that zone");
        // PR 730 review round 2: 16:00Z is 02:30 ACDT and 17:00Z is 02:30 ACST, so start and end share the same text.
        // Each field resolves to its own instant, and the unchanged plan passes the session window.
        var rollback = new DateTimeOffset(2027, 4, 3, 16, 0, 0, TimeSpan.Zero);
        var same = MeetingSafetyText.Prefill(View("accepted", rollback, 60), "Australia/Adelaide", nearDst);
        Check(same is { Start: "2027-04-04T02:30", End: "2027-04-04T02:30" }, $"start and end share their text across the rollback: {same}");
        Check(MeetingSafetyText.TryUtc(same!.Start, "Australia/Adelaide", same, PrefillField.Start, out var sameStart) && sameStart == rollback, $"start resolves to 16:00Z: {sameStart:o}");
        Check(MeetingSafetyText.TryUtc(same.End, "Australia/Adelaide", same, PrefillField.End, out var sameEnd) && sameEnd == rollback.AddHours(1), $"end resolves to 17:00Z: {sameEnd:o}");
        Check(MeetingSafetyText.TryUtc(same.End, "Australia/Adelaide", same, PrefillField.CheckIn, out var sameCheck) && sameCheck == rollback.AddHours(1), "a check-in added from the end keeps the end's instant");
        Check(MeetingSafetyPolicy.ValidWindow(sameStart, sameEnd, "Australia/Adelaide", nearDst), "the unchanged plan passes the session window");
        Check(MeetingSafetyText.TryUtc("2027-04-04T05:00", "Australia/Adelaide", fill, PrefillField.End, out var edited) && edited == new DateTimeOffset(2027, 4, 3, 19, 30, 0, TimeSpan.Zero), "an edited value is converted as typed");

        // PR 730 review: further ahead than a safety session may start (30 days), nothing fills in and the member is told why.
        Check(MeetingSafetyLimits.StartDaysAhead == MeetingSafetyPolicy.StartDaysAhead, "client and domain safety window agree");
        var far = View("accepted", now.AddDays(MeetingSafetyLimits.StartDaysAhead).AddMinutes(1), 60);
        Check(MeetingSafetyText.Prefill(far, "UTC", now) is null && MeetingSafetyText.TooFarAhead(far, now), "beyond the safety window: no prefill, told why");
        Check(MeetingSafetyText.TooFarText.Contains("more than 30 days away"), "the line names the window");
        var edge = View("accepted", now.AddDays(MeetingSafetyLimits.StartDaysAhead), 60);
        Check(MeetingSafetyText.Prefill(edge, "UTC", now) is not null && !MeetingSafetyText.TooFarAhead(edge, now), "on the last allowed day: filled in");
        Check(!MeetingSafetyText.TooFarAhead(View("cancelled", far.StartsAt, 60), now), "only an accepted meet-up is 'too far'");
        Check(MeetupPolicy.SafetyWindowOpen(Row(MeetupStatus.Accepted, now.AddDays(30)), now) && !MeetupPolicy.SafetyWindowOpen(Row(MeetupStatus.Accepted, now.AddDays(31)), now), "domain window matches");
        Check(MeetingSafetyPolicy.ValidWindow(now.AddDays(30), now.AddDays(30).AddHours(1), "UTC", now) && !MeetingSafetyPolicy.ValidWindow(now.AddDays(30).AddMinutes(1), now.AddDays(30).AddHours(1), "UTC", now), "session window unchanged at 30 days");
        Check(MeetingSafetyText.Prefill(View("accepted", at, 60, MeetingSafetyText.RemovedVenue), "UTC", now)?.Place == "", "a removed place is left blank");
        Check(MeetingSafetyText.RemovedVenue == ContentRemovalPolicy.RemovedVenue, "removed-place text matches the API's");
        Check(MeetingSafetyText.Prefill(View("accepted", at, 60, new string('x', 200)), "UTC", now)?.Place.Length == MeetingSafetyText.PlaceMax, "place trimmed to the field");

        // Nothing to fill in: the clock defaults apply.
        Check(MeetingSafetyText.Prefill(null, "UTC", now) is null, "not found (not a party): no prefill");
        foreach (var state in new[] { "pending", "declined", "withdrawn", "cancelled", "expired", "past" })
            Check(MeetingSafetyText.Prefill(View(state, at, 60), "UTC", now) is null, $"{state}: no prefill");
        Check(MeetingSafetyText.Prefill(View("accepted", now.AddMinutes(-5), 60), "UTC", now) is null, "already started: no prefill");
        Check(MeetingSafetyText.Prefill(View("accepted", at, 60), "Not/AZone", now) is null, "unknown zone: no prefill");
        Console.WriteLine($"PASS: {count} meet-up safety prefill cases.");
    }
}
