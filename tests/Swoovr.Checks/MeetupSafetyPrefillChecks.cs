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
        Check(fill is { Start: "2026-12-02T11:00", End: "2026-12-02T12:30", Place: "Fictional Cafe, Norwood" }, $"accepted meet-up in the member's zone: {fill}");
        fill = MeetingSafetyText.Prefill(View("accepted", at, 60), "UTC", now);
        Check(fill is { Start: "2026-12-02T00:30", End: "2026-12-02T01:30" }, $"same meet-up in UTC: {fill}");
        fill = MeetingSafetyText.Prefill(View("accepted", at, null), "UTC", now);
        Check(fill?.End == "2026-12-02T02:30", "no length: the form's usual two hours");
        // A daylight-saving change inside the meet-up: the end is its real end, in local time.
        var dst = new DateTimeOffset(2027, 4, 3, 15, 0, 0, TimeSpan.Zero); // 01:30 ACDT; clocks go back at 03:00 ACDT
        fill = MeetingSafetyText.Prefill(View("accepted", dst, 240), "Australia/Adelaide", now);
        Check(fill is { Start: "2027-04-04T01:30", End: "2027-04-04T04:30" }, $"across the daylight-saving change: {fill}");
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
