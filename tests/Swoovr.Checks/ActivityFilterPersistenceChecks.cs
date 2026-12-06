using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Swoovr.Api.Accounts;
using Swoovr.Api.Profiles;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 830 (D544) on real PostgreSQL: the activity filter in Explore (PeopleAsync). Only people who take part and show the
/// matching signal are listed in Online now and Active in the last …; everyone else stays in All. Band edges in whole UTC
/// days, stale presence, blocks, modes and mode pauses still apply, the filter is applied in the candidate query so the recency
/// window (Explore's page) fills with people it lists, the order of the people kept is unchanged, a saved value the viewer can
/// no longer use applies as All, the host switch off makes every filter All, nothing in a card says why anyone is listed, and
/// the export carries the switches, the day and the filter. New columns default off for existing rows.
/// </summary>
static class ActivityFilterPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_activity_filter_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(original) { Database = name, Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(connection).Options;
            await using (var migrate = new SwoovrDbContext(options)) await migrate.Database.MigrateAsync();
            await RunAsync(options, connection, check);
        }
        finally { await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync(); }
    }

    private static async Task RunAsync(DbContextOptions<SwoovrDbContext> options, string connection, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        var today = ActivityPolicy.Today(now);
        const string friends = ConnectionModeIds.Friends, activities = ConnectionModeIds.Activities, market = "adelaide";
        var on = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Explore:OnlineStatus"] = "true", ["Explore:Activity:Enabled"] = "true" }).Build();
        var hostOff = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Explore:OnlineStatus"] = "true" }).Build();
        await using (var sql = new NpgsqlConnection(connection))
        {
            await sql.OpenAsync();
            await using var open = new NpgsqlCommand("UPDATE registration_availability SET public_enabled = true WHERE id = 1", sql);
            await open.ExecuteNonQueryAsync();
        }
        // onlineIn: takes part, online, active a minute ago. stale: same, active 10 minutes ago. onlineNoPart: online but not
        // taking part. onlineHidden: taking part, online switch off. day0/day1/day2/day10/day30/day31: take part and show recent
        // activity, last active that many UTC days ago. recentHidden: takes part, recent switch off. recentNoPart: shows recent,
        // doesn't take part. quiet: nothing on. blocked: everything on, blocked by the viewer. otherMode: only in Activities.
        // paused: paused Friends.
        Guid viewer = Guid.NewGuid(), onlineIn = Guid.NewGuid(), stale = Guid.NewGuid(), onlineNoPart = Guid.NewGuid(), onlineHidden = Guid.NewGuid(),
            day0 = Guid.NewGuid(), day1 = Guid.NewGuid(), day2 = Guid.NewGuid(), day10 = Guid.NewGuid(), day30 = Guid.NewGuid(), day31 = Guid.NewGuid(),
            recentHidden = Guid.NewGuid(), recentNoPart = Guid.NewGuid(), quiet = Guid.NewGuid(), blocked = Guid.NewGuid(), otherMode = Guid.NewGuid(), paused = Guid.NewGuid();
        var listed = new[] { onlineIn, stale, onlineNoPart, onlineHidden, day0, day1, day2, day10, day30, day31, recentHidden, recentNoPart, quiet };
        await using (var db = new SwoovrDbContext(options))
        {
            var minute = 0;
            void Member(Guid id, bool online = false, bool recent = false, bool part = false, DateTimeOffset? at = null, DateOnly? day = null, params string[] modes)
            {
                db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "activity-filter-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional activity member " + minute, AgeStatus = AgeStatus.Attested,
                    DateOfBirth = new DateOnly(1990, 1, 1), HomeMarketId = market, ShowOnline = online, ShowRecentActivity = recent, ActivityFilters = part, ActiveAt = at, ActiveOn = day });
                foreach (var mode in modes.Length == 0 ? [friends] : modes)
                    db.MemberModes.Add(new MemberMode { AccountId = id, ModeId = mode, Enabled = true, Visible = true, UpdatedAt = now.AddMinutes(-minute), PausedAt = id == paused ? now : null });
                minute++;
            }
            Member(viewer, online: true, recent: true, part: true, at: now, day: today, modes: [friends, activities]);
            Member(onlineIn, online: true, part: true, at: now.AddMinutes(-1));
            Member(stale, online: true, part: true, at: now.AddMinutes(-10));
            Member(onlineNoPart, online: true, at: now.AddMinutes(-1));
            Member(onlineHidden, part: true, at: now.AddMinutes(-1));
            Member(day0, recent: true, part: true, day: today);
            Member(day1, recent: true, part: true, day: today.AddDays(-1));
            Member(day2, recent: true, part: true, day: today.AddDays(-2));
            Member(day10, recent: true, part: true, day: today.AddDays(-10));
            Member(day30, recent: true, part: true, day: today.AddDays(-30));
            Member(day31, recent: true, part: true, day: today.AddDays(-31));
            Member(recentHidden, part: true, day: today);
            Member(recentNoPart, recent: true, day: today);
            Member(quiet);
            Member(blocked, online: true, recent: true, part: true, at: now, day: today);
            Member(otherMode, online: true, recent: true, part: true, at: now, day: today, modes: [activities]);
            Member(paused, online: true, recent: true, part: true, at: now, day: today);
            db.Blocks.Add(new Block { BlockerAccountId = viewer, BlockedAccountId = blocked, CreatedAt = now });
            await db.SaveChangesAsync();
        }

        async Task<List<Guid>> Explore(Guid who, IConfiguration configuration, string mode = friends)
        {
            await using var db = new SwoovrDbContext(options);
            var profile = await db.MemberProfiles.SingleAsync(p => p.AccountId == who);
            var selected = await db.ConnectionModes.SingleAsync(m => m.Id == mode);
            var own = await db.MemberModes.SingleAsync(m => m.AccountId == who && m.ModeId == mode);
            var facts = await ProfileEndpoints.FactsAsync(db, [who], mode, today, default, now);
            var cards = await ProfileEndpoints.PeopleAsync(db, configuration, profile, selected, own, facts[who], market, now, default);
            var ids = await db.MemberProfiles.ToDictionaryAsync(p => p.PublicId, p => p.AccountId);
            return cards.Select(c => ids[c.Id]).ToList();
        }
        async Task Filter(string? activity, string mode = friends)
        {
            await using var db = new SwoovrDbContext(options);
            var filter = await db.ModeFilters.FindAsync([viewer, mode]);
            if (filter is null) db.ModeFilters.Add(new ModeFilter { AccountId = viewer, ModeId = mode, Activity = activity, UpdatedAt = now });
            else filter.Activity = activity;
            await db.SaveChangesAsync();
        }
        async Task Viewer(Action<MemberProfile> change)
        {
            await using var db = new SwoovrDbContext(options);
            change(await db.MemberProfiles.SingleAsync(p => p.AccountId == viewer));
            await db.SaveChangesAsync();
        }

        var all = await Explore(viewer, on);
        check("D544 All lists everyone eligible, whatever their activity switches", listed.All(all.Contains));
        check("D544 blocks, other modes and paused modes still leave people out", !all.Contains(blocked) && !all.Contains(otherMode) && !all.Contains(paused));

        await Filter(ActivityPolicy.Online);
        var online = await Explore(viewer, on);
        check("D544 Online now lists only people who take part and show online, active in the last 5 minutes", online.SequenceEqual([onlineIn]));
        check("D544 Online now: stale presence, not taking part and hidden online are out", !online.Contains(stale) && !online.Contains(onlineNoPart) && !online.Contains(onlineHidden));
        check("D544 Online now: a block still hides someone online", !online.Contains(blocked));
        var cards = await CardsAsync(options, on, viewer, friends, market, now);
        check("D544 a filtered card says nothing extra (no time, no band)", JsonSerializer.Serialize(cards).IndexOf("activeOn", StringComparison.OrdinalIgnoreCase) < 0
            && JsonSerializer.Serialize(cards).IndexOf("ActiveAt", StringComparison.OrdinalIgnoreCase) < 0);

        var expected = new Dictionary<string, Guid[]>
        {
            [ActivityPolicy.Day] = [day0, day1],
            [ActivityPolicy.ThreeDays] = [day0, day1, day2],
            [ActivityPolicy.Week] = [day0, day1, day2],
            [ActivityPolicy.TwoWeeks] = [day0, day1, day2, day10],
            [ActivityPolicy.Month] = [day0, day1, day2, day10, day30],
        };
        foreach (var (window, people) in expected)
        {
            await Filter(window);
            var shown = await Explore(viewer, on);
            check($"D544 {window} lists exactly the people inside the window (UTC day edges)", shown.ToHashSet().SetEquals(people));
            check($"D544 {window} no ranking change: the order is All's order", shown.SequenceEqual(all.Where(shown.Contains)));
        }
        await Filter(ActivityPolicy.Month);
        var month = await Explore(viewer, on);
        check("D544 30d: day 31, hidden recent activity and not taking part are out", !month.Contains(day31) && !month.Contains(recentHidden) && !month.Contains(recentNoPart) && !month.Contains(quiet));

        // Mutual use: a viewer who stops taking part (or hides their own recent activity) gets All, never an empty list.
        await Viewer(p => p.ActivityFilters = false);
        check("D544 a viewer who doesn't take part: the saved filter applies as All", (await Explore(viewer, on)).SequenceEqual(all));
        await Viewer(p => (p.ActivityFilters, p.ShowRecentActivity) = (true, false));
        check("D544 a viewer hiding their own recent activity can't use a day window (All)", (await Explore(viewer, on)).SequenceEqual(all));
        await Viewer(p => p.ShowRecentActivity = true);
        check("D544 host switch off: every filter is All", (await Explore(viewer, hostOff)).SequenceEqual(all));

        // Mode isolation: Friends' filter doesn't narrow Activities.
        check("D544 per mode: Activities isn't narrowed by Friends' filter", (await Explore(viewer, on, activities)).Contains(otherMode));

        // The person filtered out still sees the viewer: viewer-only.
        check("D544 viewer-only: someone left out by the viewer's filter still sees the viewer", (await Explore(quiet, on)).Contains(viewer));

        // Explore's page: the filter is in the candidate query, so the recency window (ExploreLimit * 4) fills with people it lists.
        var crowd = Enumerable.Range(0, ProfileEndpoints.ExploreLimit * 4).Select(_ => Guid.NewGuid()).ToList();
        var late = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            var n = 0;
            foreach (var id in crowd.Append(late))
            {
                db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "activity-crowd-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional crowd member " + n, AgeStatus = AgeStatus.Attested,
                    DateOfBirth = new DateOnly(1990, 1, 1), HomeMarketId = market, ShowRecentActivity = id == late, ActivityFilters = id == late, ActiveOn = id == late ? today : null });
                db.MemberModes.Add(new MemberMode { AccountId = id, ModeId = friends, Enabled = true, Visible = true, UpdatedAt = id == late ? now.AddDays(-5) : now.AddMinutes(1 + n) });
                n++;
            }
            await db.SaveChangesAsync();
        }
        await Filter(null);
        check("D544 fixture: without the filter the newer crowd fills the page and late is cut", !(await Explore(viewer, on)).Contains(late));
        await Filter(ActivityPolicy.Day);
        var paged = await Explore(viewer, on);
        check("D544 applied in the candidate query: the page fills with people the filter lists", paged.Contains(late) && !crowd.Any(paged.Contains));

        // Export: the switches, the day and the filter. Defaults off for rows written without the columns.
        await using (var db = new SwoovrDbContext(options))
        {
            var export = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == viewer), now, default));
            check("D544 the export carries the switches, the day and the filter", export.Contains("\"ShowRecentActivity\":true", StringComparison.Ordinal)
                && export.Contains("\"ActivityFilters\":true", StringComparison.Ordinal) && export.Contains("\"ActiveOn\":\"" + today.ToString("yyyy-MM-dd"), StringComparison.Ordinal)
                && export.Contains("\"Activity\":\"24h\"", StringComparison.Ordinal));
        }
        await using (var sql = new NpgsqlConnection(connection))
        {
            await sql.OpenAsync();
            await using var read = new NpgsqlCommand("SELECT string_agg(column_name || '=' || coalesce(column_default, 'null') || ':' || is_nullable, ',' ORDER BY column_name) FROM information_schema.columns "
                + "WHERE table_name = 'member_profiles' AND column_name IN ('show_recent_activity', 'activity_filters', 'active_on')", sql);
            check("D544 existing profiles get both switches off and no day", (string?)await read.ExecuteScalarAsync() == "active_on=null:YES,activity_filters=false:NO,show_recent_activity=false:NO");
        }
    }

    private static async Task<List<Swoovr.Contracts.ProfileCard>> CardsAsync(DbContextOptions<SwoovrDbContext> options, IConfiguration configuration, Guid who, string mode, string market, DateTimeOffset now)
    {
        await using var db = new SwoovrDbContext(options);
        var profile = await db.MemberProfiles.SingleAsync(p => p.AccountId == who);
        var selected = await db.ConnectionModes.SingleAsync(m => m.Id == mode);
        var own = await db.MemberModes.SingleAsync(m => m.AccountId == who && m.ModeId == mode);
        var facts = await ProfileEndpoints.FactsAsync(db, [who], mode, ActivityPolicy.Today(now), default, now);
        return await ProfileEndpoints.PeopleAsync(db, configuration, profile, selected, own, facts[who], market, now, default);
    }
}
