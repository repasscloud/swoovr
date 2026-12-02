using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Swoovr.Api.Accounts;
using Swoovr.Api.Profiles;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D526 (Q210 A, #59) on real PostgreSQL: member_availability (one row per member, modes as text[], cascade on account
/// delete) and mode_filters.available_now (false by default). The time zone comes from an active checked-in trip, else the
/// Home city, else UTC. Explore (PeopleAsync) puts the status on cards only in a picked mode and only while it is active;
/// "Available now" keeps exactly the people available in this mode (even past the recency window), keeps their order and is
/// viewer-only; FactsAsync agrees. The export carries the status and the filter; the sweep deletes ended rows only.
/// </summary>
static class AvailabilityPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        // Its own disposable database, so registration availability and other fixtures can't change who is a candidate.
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_availability_" + Guid.NewGuid().ToString("N");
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
        const string mode = ConnectionModeIds.Friends, market = "adelaide";
        var configuration = new ConfigurationBuilder().Build();
        await using (var sql = new NpgsqlConnection(connection))
        {
            await sql.OpenAsync();
            await using var open = new NpgsqlCommand("UPDATE registration_availability SET public_enabled = true WHERE id = 1", sql);
            await open.ExecuteNonQueryAsync();
        }
        const int home = 990_526, away = 990_527;
        var viewer = Guid.NewGuid();
        // friends: available in Friends; business: available in Business only; ended: its status ended a minute ago;
        // never: no status; traveller: available in Friends, checked in to a trip in another time zone.
        Guid friends = Guid.NewGuid(), business = Guid.NewGuid(), ended = Guid.NewGuid(), never = Guid.NewGuid(), traveller = Guid.NewGuid();
        var people = new[] { friends, business, ended, never, traveller };
        await using (var db = new SwoovrDbContext(options))
        {
            db.GeoCities.AddRange(new GeoCity { GeoNameId = home, Name = "Fictional Home", AsciiName = "Fictional Home", CountryCode = "AU", CountryName = "Australia", TimeZone = "Australia/Adelaide" },
                new GeoCity { GeoNameId = away, Name = "Fictional Away", AsciiName = "Fictional Away", CountryCode = "US", CountryName = "United States", TimeZone = "America/Los_Angeles" });
            var minute = 0;
            foreach (var id in people.Prepend(viewer))
            {
                db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "availability-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional available member " + minute, AgeStatus = AgeStatus.Attested,
                    DateOfBirth = new DateOnly(1990, 1, 1), HomeMarketId = market, HomeGeoNameId = id == never ? null : home });
                db.MemberModes.Add(new MemberMode { AccountId = id, ModeId = mode, Enabled = true, Visible = true, UpdatedAt = now.AddMinutes(-minute++) });
                db.MemberModes.Add(new MemberMode { AccountId = id, ModeId = ConnectionModeIds.Business, Enabled = true, Visible = true, UpdatedAt = now });
            }
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            db.Trips.Add(new Trip { Id = Guid.NewGuid(), AccountId = traveller, GeoNameId = away, Arrival = today.AddDays(-1), Departure = today.AddDays(3), Visible = true,
                CreatedAt = now, UpdatedAt = now, ArrivedAt = now.AddHours(-1), ArrivalMarketId = market, ArrivalMethod = ArrivalMethod.DeviceLocation });
            await db.SaveChangesAsync();
        }

        await using (var db = new SwoovrDbContext(options))
        {
            var profiles = await db.MemberProfiles.ToDictionaryAsync(p => p.AccountId);
            check("D526 zone: the Home city's time zone", await AvailabilityEndpoints.TimeZoneAsync(db, profiles[friends], now, default) == "Australia/Adelaide");
            check("D526 zone: an active checked-in trip's destination first", await AvailabilityEndpoints.TimeZoneAsync(db, profiles[traveller], now, default) == "America/Los_Angeles");
            check("D526 zone: UTC without either", await AvailabilityEndpoints.TimeZoneAsync(db, profiles[never], now, default) == "UTC");
            void Set(Guid who, string[] modes, AvailabilityChoice choice, DateTimeOffset until, string zone = "Australia/Adelaide") =>
                db.MemberAvailabilities.Add(new MemberAvailability { AccountId = who, Modes = [.. modes], Choice = choice, TimeZone = zone, Until = until, SetAt = now });
            Set(friends, [mode], AvailabilityChoice.UntilMidnight, AvailabilityPolicy.EndsAt(AvailabilityChoice.UntilMidnight, "Australia/Adelaide", now));
            Set(business, [ConnectionModeIds.Business], AvailabilityChoice.TwoHours, now.AddHours(2));
            Set(ended, [mode], AvailabilityChoice.TwoHours, now.AddMinutes(-1));
            Set(traveller, [mode, ConnectionModeIds.Business], AvailabilityChoice.ThisWeekend, AvailabilityPolicy.EndsAt(AvailabilityChoice.ThisWeekend, "America/Los_Angeles", now), "America/Los_Angeles");
            await db.SaveChangesAsync();
        }
        await using (var sql = new NpgsqlConnection(connection))
        {
            await sql.OpenAsync();
            await using (var empty = new NpgsqlCommand($"INSERT INTO member_availability (account_id, modes, choice, time_zone, until, set_at) VALUES ('{never}', '{{}}', 'TwoHours', 'UTC', now(), now())", sql))
            {
                var refused = false;
                try { await empty.ExecuteNonQueryAsync(); } catch (PostgresException) { refused = true; }
                check("D526 a status needs at least one mode (database check)", refused);
            }
            await using (var read = new NpgsqlCommand($"SELECT choice || '|' || array_to_string(modes, ',') FROM member_availability WHERE account_id = '{traveller}'", sql))
                check("D526 stored as the choice and a text[] of modes", (string?)await read.ExecuteScalarAsync() == "ThisWeekend|friends,business");
        }

        async Task<List<Swoovr.Contracts.ProfileCard>> Cards(Guid who)
        {
            await using var db = new SwoovrDbContext(options);
            var profile = await db.MemberProfiles.SingleAsync(p => p.AccountId == who);
            var selected = await db.ConnectionModes.SingleAsync(m => m.Id == mode);
            var own = await db.MemberModes.SingleAsync(m => m.AccountId == who && m.ModeId == mode);
            var facts = await ProfileEndpoints.FactsAsync(db, [who], mode, DateOnly.FromDateTime(now.UtcDateTime), default, now);
            return await ProfileEndpoints.PeopleAsync(db, configuration, profile, selected, own, facts[who], market, now, default);
        }
        Dictionary<Guid, Guid> ids;
        await using (var db = new SwoovrDbContext(options)) ids = await db.MemberProfiles.ToDictionaryAsync(p => p.PublicId, p => p.AccountId);
        var before = await Cards(viewer);
        var byAccount = before.ToDictionary(c => ids[c.Id]);
        check("D526 fixture: without the filter the viewer sees everyone", people.All(byAccount.ContainsKey));
        check("D526 card: available in this mode shows the status", byAccount[friends].Available is { Choice: "until-midnight", Label: "Available until midnight" } a && a.Until > now);
        check("D526 card: a status set for another mode doesn't show", byAccount[business].Available is null);
        check("D526 card: an ended status doesn't show, even before the sweep", byAccount[ended].Available is null && byAccount[never].Available is null);
        check("D526 card: a traveller's weekend status shows", byAccount[traveller].Available is { Choice: "this-weekend" });

        await using (var db = new SwoovrDbContext(options))
        {
            var facts = await ProfileEndpoints.FactsAsync(db, [.. people], mode, DateOnly.FromDateTime(now.UtcDateTime), default, now);
            check("D526 facts: available only in a picked mode and only while active",
                facts[friends].Available && facts[traveller].Available && !facts[business].Available && !facts[ended].Available && !facts[never].Available);
            var businessFacts = await ProfileEndpoints.FactsAsync(db, [business], ConnectionModeIds.Business, DateOnly.FromDateTime(now.UtcDateTime), default, now);
            check("D526 facts: the Business status counts in Business", businessFacts[business].Available);
            db.ModeFilters.Add(new ModeFilter { AccountId = viewer, ModeId = mode, AvailableNow = true, UpdatedAt = now });
            await db.SaveChangesAsync();
        }
        await using (var db = new SwoovrDbContext(options))
        {
            check("D526 Available now persists", (await db.ModeFilters.AsNoTracking().SingleAsync(f => f.AccountId == viewer && f.ModeId == mode)).AvailableNow);
            var export = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == viewer), now, default));
            check("D526 the export carries Available now", export.Contains("\"AvailableNow\":true", StringComparison.Ordinal));
            var theirs = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == traveller), now, default));
            check("D526 the export carries the member's own status", theirs.Contains("\"choice\":\"this-weekend\"", StringComparison.Ordinal)
                && theirs.Contains("\"America/Los_Angeles\"", StringComparison.Ordinal) && theirs.Contains("\"business\"", StringComparison.Ordinal));
            var none = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == never), now, default));
            check("D526 no status: the export says none", none.Contains("\"availability\":null", StringComparison.Ordinal));
        }
        var after = (await Cards(viewer)).Select(c => ids[c.Id]).ToList();
        check("D526 Available now keeps the people available in this mode", after.Contains(friends) && after.Contains(traveller));
        check("D526 Available now leaves out other modes, ended and none", !after.Contains(business) && !after.Contains(ended) && !after.Contains(never));
        var order = before.Select(c => ids[c.Id]).ToList();
        check("D526 the order of the people kept is unchanged", after.SequenceEqual(order.Where(after.Contains)));
        check("D526 viewer-only: someone filtered out still sees the viewer", (await Cards(never)).Any(c => ids[c.Id] == viewer));

        // The recency window (four times the page) must not cut out the people the filter is for: many newer people
        // without a status, and the one available person oldest of all.
        var late = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            for (var i = 0; i < 4 * ProfileEndpoints.ExploreLimit + 5; i++)
            {
                var id = Guid.NewGuid();
                db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "availability-crowd-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional crowd member " + i, AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1991, 1, 1), HomeMarketId = market });
                db.MemberModes.Add(new MemberMode { AccountId = id, ModeId = mode, Enabled = true, Visible = true, UpdatedAt = now.AddSeconds(i) });
            }
            db.Accounts.Add(new Account { Id = late, Issuer = "https://issuer.example.test/realms/members", Subject = "availability-late-" + late, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            var lateProfile = new MemberProfile { AccountId = late, PublicId = Guid.NewGuid(), DisplayName = "Fictional late member", AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1992, 1, 1), HomeMarketId = market };
            db.MemberProfiles.Add(lateProfile);
            db.MemberModes.Add(new MemberMode { AccountId = late, ModeId = mode, Enabled = true, Visible = true, UpdatedAt = now.AddDays(-30) });
            db.MemberAvailabilities.Add(new MemberAvailability { AccountId = late, Modes = [mode], Choice = AvailabilityChoice.TwoHours, TimeZone = "UTC", Until = now.AddHours(2), SetAt = now });
            await db.SaveChangesAsync();
            ids[lateProfile.PublicId] = late;
        }
        check("D526 Available now reaches past the recency window", (await Cards(viewer)).Any(c => c.Id != Guid.Empty && ids.GetValueOrDefault(c.Id) == late));

        await using (var db = new SwoovrDbContext(options))
        {
            var removed = await AvailabilityEndpoints.PurgeAsync(db, now, default);
            check("D526 the sweep deletes ended statuses only", removed == 1 && !await db.MemberAvailabilities.AnyAsync(a => a.AccountId == ended)
                && await db.MemberAvailabilities.CountAsync() == 4);
            check("D526 End now deletes the status", await AvailabilityEndpoints.ForgetAsync(db, business, default) == 1 && !await db.MemberAvailabilities.AnyAsync(a => a.AccountId == business));
            await db.Accounts.Where(a => a.Id == friends).ExecuteDeleteAsync();
            check("D526 deleted with the account (cascade)", !await db.MemberAvailabilities.AnyAsync(a => a.AccountId == friends));
        }

        var other = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.Add(new Account { Id = other, Issuer = "https://issuer.example.test/realms/members", Subject = "availability-raw-" + other, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            await db.SaveChangesAsync();
        }
        await using (var sql = new NpgsqlConnection(connection))
        {
            await sql.OpenAsync();
            // A filter row written without the column (as by code that predates it) is off.
            await using (var insert = new NpgsqlCommand($"INSERT INTO mode_filters (account_id, mode_id, required_chips, required_match, excluded_chips, id_verified_only, visitors, sort, updated_at) SELECT '{other}', mode_id, required_chips, required_match, excluded_chips, id_verified_only, visitors, sort, updated_at FROM mode_filters WHERE account_id = '{viewer}'", sql))
                await insert.ExecuteNonQueryAsync();
            await using (var read = new NpgsqlCommand($"SELECT available_now FROM mode_filters WHERE account_id = '{other}'", sql))
                check("D526 existing filters default to Available now off", await read.ExecuteScalarAsync() is false);
        }
    }
}
