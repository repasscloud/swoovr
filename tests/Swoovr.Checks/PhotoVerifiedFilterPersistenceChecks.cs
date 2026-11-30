using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Swoovr.Api.Accounts;
using Swoovr.Api.Profiles;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D486 (DEFAULT, #718) on real PostgreSQL: Photo Verified only persists on mode_filters (false by default, so existing
/// filters are unchanged) and is in the member's export; FactsAsync reads Photo Verified as PhotoVerificationPolicy.Current
/// does (D469: verified and before its end, an empty end still current); Explore (PeopleAsync) then leaves out people
/// who aren't Photo Verified or whose badge has passed its end, keeps the rest, and never hides the viewer from anyone.
/// </summary>
static class PhotoVerifiedFilterPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        // Its own disposable database, so registration availability and other fixtures can't change who is a candidate.
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_photo_filter_" + Guid.NewGuid().ToString("N");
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
        var viewer = Guid.NewGuid();
        // current: verified, ends in a month; noEnd: verified with no end recorded (still current); expired: verified, ended
        // yesterday but not yet recorded as expired by the retention run; never: not verified; idOnly: ID Verified only.
        Guid current = Guid.NewGuid(), noEnd = Guid.NewGuid(), expired = Guid.NewGuid(), never = Guid.NewGuid(), idOnly = Guid.NewGuid();
        var people = new[] { current, noEnd, expired, never, idOnly };
        await using (var db = new SwoovrDbContext(options))
        {
            var minute = 0;
            foreach (var id in people.Prepend(viewer))
            {
                db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "photo-filter-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
                var profile = new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional photo filter member " + minute, AgeStatus = AgeStatus.Attested,
                    DateOfBirth = new DateOnly(1990, 1, 1), HomeMarketId = market };
                if (id == current) (profile.PhotoStatus, profile.PhotoVerifiedUntil) = (VerificationStatus.Verified, now.AddMonths(1));
                if (id == noEnd) (profile.PhotoStatus, profile.PhotoVerifiedUntil) = (VerificationStatus.Verified, null);
                if (id == expired) (profile.PhotoStatus, profile.PhotoVerifiedUntil) = (VerificationStatus.Verified, now.AddDays(-1));
                if (id == idOnly) (profile.IdStatus, profile.IdCheckedAt) = (VerificationStatus.Verified, now);
                db.MemberProfiles.Add(profile);
                db.MemberModes.Add(new MemberMode { AccountId = id, ModeId = mode, Enabled = true, Visible = true, UpdatedAt = now.AddMinutes(-minute++) });
            }
            await db.SaveChangesAsync();
        }

        await using (var db = new SwoovrDbContext(options))
        {
            var facts = await ProfileEndpoints.FactsAsync(db, [.. people], mode, DateOnly.FromDateTime(now.UtcDateTime), default, now);
            check("D486 facts: a current badge is Photo Verified", facts[current].PhotoVerified && facts[noEnd].PhotoVerified);
            check("D486 facts: a badge past its end isn't, even before the retention run records it", !facts[expired].PhotoVerified);
            check("D486 facts: unverified and ID Verified only aren't Photo Verified", !facts[never].PhotoVerified && !facts[idOnly].PhotoVerified && facts[idOnly].IdVerified);
        }

        async Task<List<Guid>> Explore(Guid who)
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

        var before = await Explore(viewer);
        check("D486 fixture: without the filter the viewer sees everyone", people.All(before.Contains));
        await using (var db = new SwoovrDbContext(options))
        {
            db.ModeFilters.Add(new ModeFilter { AccountId = viewer, ModeId = mode, PhotoVerifiedOnly = true, UpdatedAt = now });
            await db.SaveChangesAsync();
        }
        await using (var db = new SwoovrDbContext(options))
        {
            check("D486 Photo Verified only persists", (await db.ModeFilters.AsNoTracking().SingleAsync(f => f.AccountId == viewer && f.ModeId == mode)).PhotoVerifiedOnly);
            var export = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == viewer), now, default));
            check("D486 the export carries Photo Verified only", export.Contains("\"PhotoVerifiedOnly\":true", StringComparison.Ordinal));
        }
        var after = await Explore(viewer);
        check("D486 Photo Verified only keeps current badges", after.Contains(current) && after.Contains(noEnd));
        check("D486 Photo Verified only leaves out expired and unverified badges", !after.Contains(expired) && !after.Contains(never) && !after.Contains(idOnly));
        check("D486 the order of the people kept is unchanged", after.SequenceEqual(before.Where(after.Contains)));
        check("D486 viewer-only: the person filtered out still sees the viewer", (await Explore(never)).Contains(viewer));

        var other = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.Add(new Account { Id = other, Issuer = "https://issuer.example.test/realms/members", Subject = "photo-filter-raw-" + other, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            await db.SaveChangesAsync();
        }
        await using (var sql = new NpgsqlConnection(connection))
        {
            await sql.OpenAsync();
            // A row written without the column (as by code that predates it) is off.
            await using (var insert = new NpgsqlCommand($"INSERT INTO mode_filters (account_id, mode_id, required_chips, required_match, excluded_chips, id_verified_only, visitors, sort, updated_at) SELECT '{other}', mode_id, required_chips, required_match, excluded_chips, id_verified_only, visitors, sort, updated_at FROM mode_filters WHERE account_id = '{viewer}'", sql))
                await insert.ExecuteNonQueryAsync();
            await using (var read = new NpgsqlCommand($"SELECT photo_verified_only FROM mode_filters WHERE account_id = '{other}'", sql))
                check("D486 existing filters default to Photo Verified only off", await read.ExecuteScalarAsync() is false);
        }
    }
}
