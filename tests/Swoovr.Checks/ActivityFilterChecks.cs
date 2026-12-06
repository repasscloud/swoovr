using System.Text.Json;
using Swoovr.Api.Profiles;
using Swoovr.Contracts;
using Swoovr.Domain;

/// <summary>
/// Issue 830 (D544): activity filters and recent-activity bands. Band and window edges in whole UTC days (whatever the
/// clock's offset), online staleness, opt-in participation, mutual use, separate switches, bots, what counts as meaningful
/// activity, presets carrying the filter, the client's words (never a time), and the notice gate.
/// </summary>
static class ActivityFilterChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Activity filter check failed: " + what); checks++; }
        var now = new DateTimeOffset(2026, 12, 4, 10, 30, 0, TimeSpan.Zero);
        MemberProfile P(bool online = false, bool recent = false, bool include = false, DateTimeOffset? at = null, DateOnly? on = null, bool bot = false) =>
            new() { AccountId = Guid.NewGuid(), ShowOnline = online, ShowRecentActivity = recent, ActivityFilters = include, ActiveAt = at, ActiveOn = on, Bot = bot };
        var today = new DateOnly(2026, 12, 4);

        // Defaults: every switch off, nothing stored, filter All.
        var fresh = new MemberProfile();
        Expect(!fresh.ShowRecentActivity && !fresh.ActivityFilters && fresh.ActiveOn is null, "off by default (participation opt-in, CONFIRMED)");
        Expect(new ModeFilter().Activity is null, "a filter is All by default");
        Expect(ActivityPolicy.Filters.SequenceEqual(["all", "online", "24h", "3d", "7d", "14d", "30d"]), "the seven choices, in order");
        Expect(ActivityPolicy.Known(null) && ActivityPolicy.Known("14d") && !ActivityPolicy.Known("2d") && !ActivityPolicy.Known("ONLINE"), "only known values");

        // Window edges in whole UTC days: "the last N days" reaches back to the UTC day N days ago, inclusive.
        foreach (var (filter, days) in new[] { ("24h", 1), ("3d", 3), ("7d", 7), ("14d", 14), ("30d", 30) })
        {
            Expect(ActivityPolicy.Days(filter) == days, filter + " days");
            Expect(ActivityPolicy.Includes(filter, P(recent: true, include: true, on: today.AddDays(-days)), now), filter + ": the edge day is in");
            Expect(!ActivityPolicy.Includes(filter, P(recent: true, include: true, on: today.AddDays(-days - 1)), now), filter + ": the day before the edge is out");
            Expect(ActivityPolicy.Includes(filter, P(recent: true, include: true, on: today), now), filter + ": today is in");
        }
        // Time zones: the same instant written with any offset gives the same UTC day, so the same answer.
        foreach (var offset in new[] { -12, -5, 0, 9.5, 14 })
        {
            var local = now.ToOffset(TimeSpan.FromHours(offset));
            Expect(ActivityPolicy.Today(local) == today, $"UTC day at offset {offset}");
            Expect(ActivityPolicy.Includes("24h", P(recent: true, include: true, on: today.AddDays(-1)), local)
                && !ActivityPolicy.Includes("24h", P(recent: true, include: true, on: today.AddDays(-2)), local), $"24h edge at offset {offset}");
        }
        // Just before and after UTC midnight.
        var beforeMidnight = new DateTimeOffset(2026, 12, 4, 23, 59, 59, TimeSpan.Zero);
        var afterMidnight = new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
        var yesterdayActive = P(recent: true, include: true, on: new DateOnly(2026, 12, 3));
        Expect(ActivityPolicy.Includes("24h", yesterdayActive, beforeMidnight) && !ActivityPolicy.Includes("24h", yesterdayActive, afterMidnight), "a day drops out at UTC midnight, never at the hour of the activity");

        // Online: the 5-minute window (D410), stale presence out.
        Expect(ActivityPolicy.Includes("online", P(online: true, include: true, at: now.AddMinutes(-4)), now), "active 4 minutes ago is online");
        Expect(!ActivityPolicy.Includes("online", P(online: true, include: true, at: now.AddMinutes(-5)), now), "exactly 5 minutes is stale");
        Expect(!ActivityPolicy.Includes("online", P(online: true, include: true, at: now.AddHours(-3)), now), "stale presence is out");
        Expect(!ActivityPolicy.Includes("online", P(online: true, include: true), now), "no activity is out");

        // Participation and visibility are separate, and each constrained filter needs both.
        Expect(!ActivityPolicy.Includes("online", P(online: true, include: false, at: now), now), "online but not taking part: out of Online now");
        Expect(!ActivityPolicy.Includes("online", P(online: false, include: true, at: now), now), "taking part but hiding online: out of Online now");
        Expect(!ActivityPolicy.Includes("7d", P(recent: true, include: false, on: today), now), "showing recent but not taking part: out");
        Expect(!ActivityPolicy.Includes("7d", P(recent: false, include: true, on: today), now), "taking part but hiding recent activity: out");
        Expect(!ActivityPolicy.Includes("7d", P(online: true, include: true, at: now), now), "online alone doesn't put anyone in a recent window");
        Expect(!ActivityPolicy.Includes("online", P(recent: true, include: true, on: today), now), "recent alone doesn't put anyone in Online now");
        foreach (var hidden in new[] { P(), P(include: true), P(online: true, at: now), P(recent: true, on: today) })
            Expect(ActivityPolicy.Includes("all", hidden, now), "everyone stays eligible in All");
        Expect(!ActivityPolicy.Includes("online", P(online: true, include: true, at: now, bot: true), now) && !ActivityPolicy.Includes("24h", P(recent: true, include: true, on: today, bot: true), now),
            "official bots are never in a constrained filter");

        // Mutual use: the viewer's own switches decide which filters they can use; every plan alike (no tier here at all).
        Expect(ActivityPolicy.Usable(true, true, P()).SequenceEqual(["all"]), "not taking part: All only");
        Expect(ActivityPolicy.Usable(true, true, P(online: true, include: true)).SequenceEqual(["all", "online"]), "online shown: Online now");
        Expect(ActivityPolicy.Usable(true, false, P(online: true, include: true)).SequenceEqual(["all"]), "online status not offered by the host: no Online now");
        Expect(ActivityPolicy.Usable(true, true, P(recent: true, include: true)).SequenceEqual(["all", "24h", "3d", "7d", "14d", "30d"]), "recent shown: the day windows");
        Expect(ActivityPolicy.Usable(true, true, P(online: true, recent: true)).SequenceEqual(["all"]), "showing both but not taking part: All only");
        Expect(ActivityPolicy.Usable(false, true, P(online: true, recent: true, include: true)).SequenceEqual(["all"]), "host off: All only");
        Expect(ActivityPolicy.Effective("7d", true, true, P(online: true, include: true)) == "all", "a saved filter the viewer can't use applies as All");
        Expect(ActivityPolicy.Effective("7d", true, true, P(recent: true, include: true)) == "7d" && ActivityPolicy.Effective(null, true, true, P(recent: true, include: true)) == "all", "a usable filter applies");

        // The public band: day, week, month, then nothing. Mutual; never for bots or oneself; never a time.
        var viewer = P(recent: true);
        Expect(ActivityPolicy.Band(true, viewer, P(recent: true, on: today), now) == "day" && ActivityPolicy.Band(true, viewer, P(recent: true, on: today.AddDays(-1)), now) == "day", "today and yesterday: day");
        Expect(ActivityPolicy.Band(true, viewer, P(recent: true, on: today.AddDays(-2)), now) == "week" && ActivityPolicy.Band(true, viewer, P(recent: true, on: today.AddDays(-7)), now) == "week", "2 to 7 days: week");
        Expect(ActivityPolicy.Band(true, viewer, P(recent: true, on: today.AddDays(-8)), now) == "month" && ActivityPolicy.Band(true, viewer, P(recent: true, on: today.AddDays(-30)), now) == "month", "8 to 30 days: month");
        Expect(ActivityPolicy.Band(true, viewer, P(recent: true, on: today.AddDays(-31)), now) is null, "older than 30 days: nothing (never 'inactive')");
        Expect(ActivityPolicy.Band(true, P(), P(recent: true, on: today), now) is null, "mutual: a viewer who hides theirs sees none");
        Expect(ActivityPolicy.Band(true, viewer, P(recent: false, on: today), now) is null, "a person who hides theirs shows none");
        Expect(ActivityPolicy.Band(false, viewer, P(recent: true, on: today), now) is null, "host off: none");
        Expect(ActivityPolicy.Band(true, viewer, P(recent: true, on: today, bot: true), now) is null, "never for bots");
        Expect(ActivityPolicy.Band(true, viewer, viewer, now) is null, "never one's own, as someone else");
        Expect(ActivityPolicy.Band(true, viewer, P(recent: true, include: false, on: today), now) == "day", "the band doesn't depend on taking part in filters");

        // Meaningful activity: foreground member requests; never polling, background refreshes, push tokens or the live connection.
        Expect(OnlineStatusPolicy.Counts("GET", "/api/explore") && OnlineStatusPolicy.Counts("PUT", "/api/me/profile"), "a member's own request counts");
        Expect(!OnlineStatusPolicy.Counts("POST", "/api/me/devices") && !OnlineStatusPolicy.Counts("DELETE", "/api/me/devices/" + Guid.NewGuid()) && !OnlineStatusPolicy.Counts("GET", "/api/me/devices"),
            "push device registration (a token refresh) never counts");
        Expect(!OnlineStatusPolicy.Counts("POST", "/hubs/messages/negotiate"), "the live messaging connection never counts");
        Expect(!OnlineStatusPolicy.Counts("GET", "/api/me/notifications") && !OnlineStatusPolicy.Counts("GET", "/api/explore", background: true), "polling and background refreshes never count");

        // Presets (D538) carry the activity filter and never the server's choices; one the member can't use now becomes All, said so.
        Expect(FilterPresetEndpoints.Fields.Contains("activity") && !FilterPresetEndpoints.Fields.Contains("activityOptions"), "presets carry activity, never the options");
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var snapshot = JsonSerializer.Serialize(new FilterUpdate(null, null, [], "any", [], false, "both", null, "recent", Activity: "7d"), web);
        var (kept, keptNotices) = FilterPresetEndpoints.Restore(snapshot, ConnectionModeIds.Friends, new HashSet<Guid>(), PlanTier.Free, ["all", "24h", "3d", "7d", "14d", "30d"]);
        Expect(kept is { Activity: "7d" } && keptNotices.Count == 0, "a preset's activity applies when usable, on Free too");
        var (off, offNotices) = FilterPresetEndpoints.Restore(snapshot, ConnectionModeIds.Friends, new HashSet<Guid>(), PlanTier.Plus, ["all"]);
        Expect(off is { Activity: "all" } && offNotices.Any(n => n.Code == "activity-off"), "not usable now: All, with a notice");
        var bogus = JsonSerializer.Serialize(new FilterUpdate(null, null, [], "any", [], false, "both", null, "recent", Activity: "2h"), web);
        var (bad, badNotices) = FilterPresetEndpoints.Restore(bogus, ConnectionModeIds.Friends, new HashSet<Guid>(), PlanTier.Plus, ["all", "online"]);
        Expect(bad is { Activity: "all" } && badNotices.Any(n => n.Code == "invalid"), "an unknown activity value is left out");
        var older = JsonSerializer.Serialize(new FilterUpdate(null, null, [], "any", [], false, "both", null, "recent"), web).Replace(",\"activity\":null", "", StringComparison.Ordinal);
        Expect(FilterPresetEndpoints.Restore(older, ConnectionModeIds.Friends, new HashSet<Guid>(), PlanTier.Plus, ["all"]).View is { Activity: "all" }, "a preset from before D544 is All");

        // Words: never a time or date.
        foreach (var band in new[] { "day", "week", "month" })
            Expect(Swoovr.Client.ActivityText.Band(band) is { } text && text.StartsWith("Active in the last ", StringComparison.Ordinal) && !text.Any(char.IsDigit), "band words for " + band);
        Expect(Swoovr.Client.ActivityText.Band(null) is null && Swoovr.Client.ActivityText.Band("older") is null, "no band, no words");
        Expect(Swoovr.Client.ActivityText.Filters.Select(f => f.Value).SequenceEqual(ActivityPolicy.Filters), "the client lists every filter in order");

        // Q227: the gate sits at 0.27 (D553, in force from 6 December 2026), never with 0.26.
        Expect(PrivacyNoticeVersion.ActivityFrom == new Version(0, 27) && !PrivacyNoticeVersion.CoversActivity("0.26, 3 December 2026", new DateOnly(2027, 1, 1))
            && PrivacyNoticeVersion.CoversActivity(PrivacyNoticeVersion.Current, new DateOnly(2026, 12, 6)), "waits for notice 0.27");
        Console.WriteLine($"PASS: activity filters and bands ({checks}).");
    }
}
