using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Swoovr.Api.Accounts;
using Swoovr.Api.Profiles;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D536 (DEFAULT, #834) on real PostgreSQL: Hide people I've declined persists on mode_filters (false by default, so existing
/// filters are unchanged) and is in the member's export. Explore (PeopleAsync) then leaves out only people whose request to
/// the viewer the viewer declined, in that mode: never people who declined the viewer, never withdrawn, cancelled, ended or
/// disconnected requests, never another mode's history. A later pending or accepted request brings them back. Blocks still
/// hide people whatever the setting. It is applied in the candidate query, so the recency window fills with people the
/// viewer can see. The order of the people kept is unchanged, the person hidden still sees the viewer, and once the declined
/// record is deleted the person shows again.
/// </summary>
static class DeclinedFilterPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        // Its own disposable database, so registration availability and other fixtures can't change who is a candidate.
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_declined_filter_" + Guid.NewGuid().ToString("N");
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
        const string friends = ConnectionModeIds.Friends, activities = ConnectionModeIds.Activities, market = "adelaide";
        var configuration = new ConfigurationBuilder().Build();
        await using (var sql = new NpgsqlConnection(connection))
        {
            await sql.OpenAsync();
            await using var open = new NpgsqlCommand("UPDATE registration_availability SET public_enabled = true WHERE id = 1", sql);
            await open.ExecuteNonQueryAsync();
        }
        var viewer = Guid.NewGuid();
        // declined: sent the viewer a Friends request the viewer declined. theyDeclined: declined the viewer's request.
        // withdrawn, ended, disconnected: other endings. otherMode: the viewer declined their Activities request.
        // reconnected: declined once, then a later accepted request. blocked: declined, then the viewer blocked them.
        // plain: no history. late: no history, but listed after the recency window would end (below).
        Guid declined = Guid.NewGuid(), theyDeclined = Guid.NewGuid(), withdrawn = Guid.NewGuid(), ended = Guid.NewGuid(), disconnected = Guid.NewGuid(),
            otherMode = Guid.NewGuid(), reconnected = Guid.NewGuid(), blocked = Guid.NewGuid(), plain = Guid.NewGuid(), late = Guid.NewGuid();
        var people = new[] { declined, theyDeclined, withdrawn, ended, disconnected, otherMode, reconnected, blocked, plain };
        // Enough declined people, all more recent than late, to fill the recency window (ExploreLimit * 4) by themselves.
        var crowd = Enumerable.Range(0, ProfileEndpoints.ExploreLimit * 4).Select(_ => Guid.NewGuid()).ToList();
        await using (var db = new SwoovrDbContext(options))
        {
            var minute = 0;
            void Member(Guid id, params string[] modes)
            {
                db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "declined-filter-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional declined filter member " + minute, AgeStatus = AgeStatus.Attested,
                    DateOfBirth = new DateOnly(1990, 1, 1), HomeMarketId = market });
                foreach (var mode in modes) db.MemberModes.Add(new MemberMode { AccountId = id, ModeId = mode, Enabled = true, Visible = true, UpdatedAt = now.AddMinutes(-minute) });
                minute++;
            }
            foreach (var id in people.Prepend(viewer)) Member(id, friends, activities);
            foreach (var id in crowd) Member(id, friends);
            Member(late, friends);
            void Request(Guid from, Guid to, ConnectionRequestStatus status, string mode = friends, int minutesAgo = 60)
            {
                var (low, high) = ConnectionRequest.Pair(from, to);
                db.ConnectionRequests.Add(new ConnectionRequest { Id = Guid.NewGuid(), FromAccountId = from, ToAccountId = to, PairLow = low, PairHigh = high, ModeId = mode,
                    Status = status, CreatedAt = now.AddMinutes(-minutesAgo), AnsweredAt = now.AddMinutes(-minutesAgo + 1) });
            }
            Request(declined, viewer, ConnectionRequestStatus.Declined);
            Request(viewer, theyDeclined, ConnectionRequestStatus.Declined);
            Request(withdrawn, viewer, ConnectionRequestStatus.Withdrawn);
            Request(ended, viewer, ConnectionRequestStatus.Ended);
            Request(disconnected, viewer, ConnectionRequestStatus.Disconnected);
            Request(otherMode, viewer, ConnectionRequestStatus.Declined, activities);
            Request(reconnected, viewer, ConnectionRequestStatus.Declined, minutesAgo: 120);
            Request(reconnected, viewer, ConnectionRequestStatus.Accepted);
            Request(blocked, viewer, ConnectionRequestStatus.Declined);
            foreach (var id in crowd) Request(id, viewer, ConnectionRequestStatus.Declined);
            await db.SaveChangesAsync();
        }

        async Task<List<Guid>> Explore(Guid who, string mode = friends)
        {
            await using var db = new SwoovrDbContext(options);
            var profile = await db.MemberProfiles.SingleAsync(p => p.AccountId == who);
            var selected = await db.ConnectionModes.SingleAsync(m => m.Id == mode);
            var own = await db.MemberModes.SingleAsync(m => m.AccountId == who && m.ModeId == mode);
            var facts = await ProfileEndpoints.FactsAsync(db, [who], mode, DateOnly.FromDateTime(now.UtcDateTime), default, now);
            var cards = await ProfileEndpoints.PeopleAsync(db, configuration, profile, selected, own, facts[who], market, now, default);
            var ids = await db.MemberProfiles.ToDictionaryAsync(p => p.PublicId, p => p.AccountId);
            return cards.Select(c => ids[c.Id]).ToList();
        }
        async Task Filter(Guid who, string mode, bool on)
        {
            await using var db = new SwoovrDbContext(options);
            var filter = await db.ModeFilters.FindAsync([who, mode]);
            if (filter is null) db.ModeFilters.Add(new ModeFilter { AccountId = who, ModeId = mode, HideDeclined = on, UpdatedAt = now });
            else filter.HideDeclined = on;
            await db.SaveChangesAsync();
        }

        var before = await Explore(viewer);
        check("D536 fixture: without the filter the viewer sees everyone in the window", people.Where(p => p != blocked).All(before.Contains) && crowd.Take(10).All(before.Contains));
        check("D536 fixture: without the filter the recency window ends before late", !before.Contains(late));

        // A block hides the person whatever the setting, and later the filter keeps them hidden.
        await using (var db = new SwoovrDbContext(options))
        {
            db.Blocks.Add(new Block { BlockerAccountId = viewer, BlockedAccountId = blocked, CreatedAt = now });
            await db.SaveChangesAsync();
        }
        check("D536 blocks still hide with the filter off", !(await Explore(viewer)).Contains(blocked));
        var activitiesBefore = await Explore(viewer, activities);
        check("D536 fixture: Activities lists the person whose Activities request was declined", activitiesBefore.Contains(otherMode));

        await Filter(viewer, friends, true);
        await using (var db = new SwoovrDbContext(options))
        {
            check("D536 Hide people I've declined persists", (await db.ModeFilters.AsNoTracking().SingleAsync(f => f.AccountId == viewer && f.ModeId == friends)).HideDeclined);
            var export = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == viewer), now, default));
            check("D536 the export carries Hide people I've declined", export.Contains("\"HideDeclined\":true", StringComparison.Ordinal));
        }
        var after = await Explore(viewer);
        check("D536 leaves out the person whose request the viewer declined", !after.Contains(declined));
        check("D536 directionality: someone who declined the viewer is never left out (nothing reveals it)", after.Contains(theyDeclined));
        check("D536 only Declined: withdrawn, ended and disconnected stay", after.Contains(withdrawn) && after.Contains(ended) && after.Contains(disconnected));
        check("D536 a later accepted request supersedes the decline", after.Contains(reconnected));
        check("D536 mode isolation: another mode's decline doesn't count here", after.Contains(otherMode));
        check("D536 people with no history stay", after.Contains(plain));
        check("D536 blocks still hide with the filter on", !after.Contains(blocked));
        check("D536 applied in the candidate query: the window fills with people the viewer can see", after.Contains(late) && !crowd.Any(after.Contains));
        check("D536 no ranking effect: the order of the people kept is unchanged", after.Where(before.Contains).SequenceEqual(before.Where(after.Contains)));
        check("D536 viewer-only: the person left out still sees the viewer", (await Explore(declined)).Contains(viewer));
        check("D536 mode isolation: Friends' setting doesn't change Activities", (await Explore(viewer, activities)).SequenceEqual(activitiesBefore));
        await Filter(viewer, activities, true);
        check("D536 Activities' own setting leaves out its own decline", !(await Explore(viewer, activities)).Contains(otherMode));
        await Filter(viewer, activities, false);

        // A new pending request from them shows them again (it is in the viewer's requests anyway).
        await using (var db = new SwoovrDbContext(options))
        {
            var (low, high) = ConnectionRequest.Pair(declined, viewer);
            db.ConnectionRequests.Add(new ConnectionRequest { Id = Guid.NewGuid(), FromAccountId = declined, ToAccountId = viewer, PairLow = low, PairHigh = high, ModeId = friends,
                Status = ConnectionRequestStatus.Pending, CreatedAt = now });
            await db.SaveChangesAsync();
        }
        check("D536 a new pending request supersedes the decline", (await Explore(viewer)).Contains(declined));
        await using (var db = new SwoovrDbContext(options))
        {
            await db.ConnectionRequests.Where(r => r.FromAccountId == declined && r.Status == ConnectionRequestStatus.Pending).ExecuteDeleteAsync();
        }
        check("D536 withdrawn again: hidden again", !(await Explore(viewer)).Contains(declined));

        // Retention: once the declined record is deleted (as with either account at final deletion), the person shows again.
        await using (var db = new SwoovrDbContext(options))
        {
            await db.ConnectionRequests.Where(r => r.FromAccountId == declined && r.ToAccountId == viewer).ExecuteDeleteAsync();
        }
        check("D536 a deleted declined record no longer hides the person", (await Explore(viewer)).Contains(declined));

        // Turning it off shows everyone again (the reset).
        await Filter(viewer, friends, false);
        var reset = await Explore(viewer);
        check("D536 turning it off restores the list", reset.SequenceEqual(await Explore(viewer)) && crowd.Take(10).All(reset.Contains) && !reset.Contains(blocked));

        // Near me (Codex on PR 874): the nearest-people window (ExploreLimit * 4) is filled after the declined people are left
        // out. The 200 declined crowd appear nearer than nearby; 200 newer fillers take the whole recency window, so nearby
        // can only come in through the nearest window.
        var nearby = Guid.NewGuid();
        var fillers = Enumerable.Range(0, ProfileEndpoints.ExploreLimit * 4).Select(_ => Guid.NewGuid()).ToList();
        await using (var db = new SwoovrDbContext(options))
        {
            var n = 0;
            foreach (var id in fillers.Append(nearby))
            {
                db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "declined-filter-near-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional near member " + n, AgeStatus = AgeStatus.Attested,
                    DateOfBirth = new DateOnly(1990, 1, 1), HomeMarketId = market, AppearInNearby = id == nearby, ShowDistance = id == nearby });
                db.MemberModes.Add(new MemberMode { AccountId = id, ModeId = friends, Enabled = true, Visible = true, UpdatedAt = id == nearby ? now.AddDays(-1) : now.AddMinutes(1 + n) });
                n++;
            }
            foreach (var id in crowd) (await db.MemberProfiles.SingleAsync(p => p.AccountId == id)).AppearInNearby = true;
            (await db.MemberProfiles.SingleAsync(p => p.AccountId == viewer)).ShowDistance = true;
            await db.SaveChangesAsync();
        }
        MemberLocation At(Guid id) => new() { AccountId = id, MarketId = market, Accuracy = LocationAccuracy.Fine, ObservedAt = now, AcceptedAt = now };
        var here = (Latitude: -34.93, Longitude: 138.6);
        var appearing = crowd.Select((id, i) => (id, cell: (Latitude: here.Latitude + 0.0001 * (i + 1) / ProfileEndpoints.ExploreLimit, here.Longitude)))
            .Append((id: nearby, cell: (Latitude: here.Latitude + 0.01, here.Longitude)))
            .ToDictionary(a => a.id, a => new Swoovr.Api.Travel.NearMeEndpoints.Present(At(a.id), a.cell));
        var near = new ProfileEndpoints.NearMe(new Swoovr.Api.Travel.NearMeEndpoints.Present(At(viewer), here), appearing);
        async Task<List<Guid>> NearMe()
        {
            await using var db = new SwoovrDbContext(options);
            var profile = await db.MemberProfiles.SingleAsync(p => p.AccountId == viewer);
            var selected = await db.ConnectionModes.SingleAsync(m => m.Id == friends);
            var own = await db.MemberModes.SingleAsync(m => m.AccountId == viewer && m.ModeId == friends);
            var facts = await ProfileEndpoints.FactsAsync(db, [viewer], friends, DateOnly.FromDateTime(now.UtcDateTime), default, now);
            var cards = await ProfileEndpoints.PeopleAsync(db, configuration, profile, selected, own, facts[viewer], market, now, default, nearMe: near);
            var ids = await db.MemberProfiles.ToDictionaryAsync(p => p.PublicId, p => p.AccountId);
            return cards.Select(c => ids[c.Id]).ToList();
        }
        var nearOff = await NearMe();
        check("D536 Near me fixture: with the filter off the nearer declined crowd fills the window and nearby is cut", !nearOff.Contains(nearby));
        await Filter(viewer, friends, true);
        var nearOn = await NearMe();
        check("D536 Near me: declined people are left out before the nearest window is capped, so nearby is found", nearOn.Contains(nearby) && !crowd.Any(nearOn.Contains));
        await Filter(viewer, friends, false);

        // D526 Available now in Near me (Codex on PRs 874-878): the nearest window is capped after the availability rule too.
        // The 200 nearer crowd are not available; the 200 newer fillers are available and fill the recency window, and
        // nearby (available, older than every filler) can only come in through the nearest window.
        await using (var db = new SwoovrDbContext(options))
        {
            foreach (var id in fillers.Append(nearby))
                db.MemberAvailabilities.Add(new MemberAvailability { AccountId = id, Modes = [friends], Choice = AvailabilityChoice.TwoHours, TimeZone = "UTC", Until = now.AddHours(2), SetAt = now });
            var filter = await db.ModeFilters.FindAsync([viewer, friends]);
            filter!.AvailableNow = true;
            await db.SaveChangesAsync();
        }
        var nearAvailable = await NearMe();
        check("D526 Near me: unavailable people are left out before the nearest window is capped, so an available person nearby is found",
            nearAvailable.Contains(nearby) && !crowd.Any(nearAvailable.Contains));
        await using (var db = new SwoovrDbContext(options))
        {
            (await db.ModeFilters.FindAsync([viewer, friends]))!.AvailableNow = false;
            await db.MemberAvailabilities.Where(a => fillers.Contains(a.AccountId) || a.AccountId == nearby).ExecuteDeleteAsync();
            await db.SaveChangesAsync();
        }

        // D535 mode pause in Near me: members who paused this mode are left out before the nearest window is capped too.
        await using (var db = new SwoovrDbContext(options))
            await db.MemberModes.Where(m => crowd.Contains(m.AccountId) && m.ModeId == friends).ExecuteUpdateAsync(u => u.SetProperty(m => m.PausedAt, now));
        var nearPaused = await NearMe();
        check("D535 Near me: paused people are left out before the nearest window is capped, so nearby is found", nearPaused.Contains(nearby) && !crowd.Any(nearPaused.Contains));
        await using (var db = new SwoovrDbContext(options))
            await db.MemberModes.Where(m => crowd.Contains(m.AccountId) && m.ModeId == friends).ExecuteUpdateAsync(u => u.SetProperty(m => m.PausedAt, (DateTimeOffset?)null));

        var other = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.Add(new Account { Id = other, Issuer = "https://issuer.example.test/realms/members", Subject = "declined-filter-raw-" + other, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            await db.SaveChangesAsync();
        }
        await using (var sql = new NpgsqlConnection(connection))
        {
            await sql.OpenAsync();
            // A row written without the column (as by code that predates it) is off.
            await using (var insert = new NpgsqlCommand($"INSERT INTO mode_filters (account_id, mode_id, required_chips, required_match, excluded_chips, id_verified_only, visitors, sort, updated_at) SELECT '{other}', mode_id, required_chips, required_match, excluded_chips, id_verified_only, visitors, sort, updated_at FROM mode_filters WHERE account_id = '{viewer}' AND mode_id = 'friends'", sql))
                await insert.ExecuteNonQueryAsync();
            await using (var read = new NpgsqlCommand($"SELECT hide_declined FROM mode_filters WHERE account_id = '{other}'", sql))
                check("D536 existing filters default to Hide people I've declined off", await read.ExecuteScalarAsync() is false);
        }
    }
}
