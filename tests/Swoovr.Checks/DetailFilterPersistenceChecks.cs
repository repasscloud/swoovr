using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Swoovr.Api.Accounts;
using Swoovr.Api.Profiles;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D472 (#682) on real PostgreSQL: detail criteria persist on mode_filters (an array, empty by default) and are in the
/// member's export; Explore (PeopleAsync) leaves out exactly the people whose saved answer, hidden or shown, fails the
/// viewer's criteria, keeps unanswered and Prefer not to say, picks up a removed answer at once, keeps the rest in the same
/// order, returns nothing about answers, and never hides the viewer from the person filtered out (viewer-only).
/// </summary>
static class DetailFilterPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        // Its own disposable database, so registration availability and other fixtures can't change who is a candidate.
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_detail_filters_" + Guid.NewGuid().ToString("N");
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
        // Public registration on, so every fixture account is a candidate without a beta enrolment.
        await using (var sql = new NpgsqlConnection(connection))
        {
            await sql.OpenAsync();
            await using var open = new NpgsqlCommand("UPDATE registration_availability SET public_enabled = true WHERE id = 1", sql);
            await open.ExecuteNonQueryAsync();
        }
        var viewer = Guid.NewGuid();
        // hiddenOften: smoking "often", not published; shownNever: "never", published; unanswered; preferNot; removedOften: "often", removed later.
        Guid hiddenOften = Guid.NewGuid(), shownNever = Guid.NewGuid(), unanswered = Guid.NewGuid(), preferNot = Guid.NewGuid(), removedOften = Guid.NewGuid();
        var people = new[] { hiddenOften, shownNever, unanswered, preferNot, removedOften };
        await using (var db = new SwoovrDbContext(options))
        {
            var minute = 0;
            foreach (var id in people.Prepend(viewer))
            {
                db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "detail-filters-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional filter member " + minute, AgeStatus = AgeStatus.Attested,
                    DateOfBirth = new DateOnly(1990, 1, 1), HomeMarketId = market });
                // Distinct recency, so Explore's order is fixed.
                db.MemberModes.Add(new MemberMode { AccountId = id, ModeId = mode, Enabled = true, Visible = true, UpdatedAt = now.AddMinutes(-minute++) });
            }
            void Answer(Guid id, string json, params string[] modes) =>
                db.ProfileAttributeValues.Add(new ProfileAttributeValue { AccountId = id, AttributeId = "smoking", Value = json, Modes = [.. modes], CatalogueVersion = ProfileAttributes.Version, UpdatedAt = now });
            Answer(hiddenOften, "\"often\"");
            Answer(shownNever, "\"never\"", mode);
            Answer(preferNot, "\"prefer-not\"", mode);
            Answer(removedOften, "\"often\"", mode);
            // The viewer's own answer would rule them out of a filter like theirs, but nobody else filters: viewer-only.
            Answer(viewer, "\"often\"", mode);
            await db.SaveChangesAsync();
        }

        async Task<List<Guid>> Explore(Guid who)
        {
            await using var db = new SwoovrDbContext(options);
            var profile = await db.MemberProfiles.SingleAsync(p => p.AccountId == who);
            var selected = await db.ConnectionModes.SingleAsync(m => m.Id == mode);
            var own = await db.MemberModes.SingleAsync(m => m.AccountId == who && m.ModeId == mode);
            var facts = await ProfileEndpoints.FactsAsync(db, [who], mode, DateOnly.FromDateTime(now.UtcDateTime), default);
            var cards = await ProfileEndpoints.PeopleAsync(db, configuration, profile, selected, own, facts[who], market, now, default);
            var ids = await db.MemberProfiles.ToDictionaryAsync(p => p.PublicId, p => p.AccountId);
            return cards.Select(c => ids[c.Id]).ToList();
        }
        async Task SetFilter(Guid who, string criteria)
        {
            await using var db = new SwoovrDbContext(options);
            var filter = await db.ModeFilters.FindAsync([who, mode]);
            if (filter is null) db.ModeFilters.Add(filter = new ModeFilter { AccountId = who, ModeId = mode });
            (filter.DetailCriteria, filter.UpdatedAt) = (criteria, now);
            await db.SaveChangesAsync();
        }

        var before = await Explore(viewer);
        check("D472 fixture: without detail filters the viewer sees everyone", people.All(before.Contains));
        await SetFilter(viewer, DetailFilterPolicy.Serialize([new DetailCriterion("smoking", DetailFilterPolicy.MustNot, ["often"])]));
        await using (var db = new SwoovrDbContext(options))
        {
            var saved = await db.ModeFilters.AsNoTracking().SingleAsync(f => f.AccountId == viewer && f.ModeId == mode);
            check("D472 detail criteria persist", DetailFilterPolicy.Parse(saved.DetailCriteria) is [{ Detail: "smoking", Mode: DetailFilterPolicy.MustNot, Options: ["often"] }]);
            var export = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == viewer), now, default));
            check("D472 the export carries the member's detail filters", export.Contains("\"detailFilters\"", StringComparison.Ordinal) && export.Contains("mustNot", StringComparison.Ordinal));
        }
        var after = await Explore(viewer);
        check("D472 must not have: a hidden answer leaves the person out", !after.Contains(hiddenOften));
        check("D472 must not have: a published answer leaves the person out", !after.Contains(removedOften));
        check("D472 other answers, unanswered and prefer not to say are kept", after.Contains(shownNever) && after.Contains(unanswered) && after.Contains(preferNot));
        check("D472 the order of the people kept is unchanged", after.SequenceEqual(before.Where(after.Contains)) && after.SequenceEqual(before.Where(p => p != hiddenOften && p != removedOften)));
        check("D472 viewer-only: the person filtered out still sees the viewer", (await Explore(hiddenOften)).Contains(viewer));

        await SetFilter(viewer, DetailFilterPolicy.Serialize([new DetailCriterion("smoking", DetailFilterPolicy.Must, ["never"])]));
        var must = await Explore(viewer);
        check("D472 must have: keeps the match, unanswered and prefer not to say; leaves out other answers", must.Contains(shownNever) && must.Contains(unanswered) && must.Contains(preferNot)
            && !must.Contains(hiddenOften) && !must.Contains(removedOften));

        await SetFilter(viewer, DetailFilterPolicy.Serialize([new DetailCriterion("smoking", DetailFilterPolicy.MustNot, ["often"])]));
        await using (var db = new SwoovrDbContext(options))
        {
            db.ProfileAttributeValues.Remove(await db.ProfileAttributeValues.SingleAsync(v => v.AccountId == removedOften && v.AttributeId == "smoking"));
            await db.SaveChangesAsync();
        }
        check("D472 removing an answer removes its eligibility at once", (await Explore(viewer)).Contains(removedOften));

        // A criterion the catalogue no longer allows (relationship style, a measure) is ignored, never excluding anyone.
        await SetFilter(viewer, "[{\"detail\":\"relationship-structure\",\"mode\":\"must\",\"options\":[\"open\"]},{\"detail\":\"height\",\"mode\":\"must\",\"options\":[\"180\"]}]");
        check("D472 ineligible saved criteria are ignored", people.All((await Explore(viewer)).Contains));

        var other = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.Add(new Account { Id = other, Issuer = "https://issuer.example.test/realms/members", Subject = "detail-filters-raw-" + other, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            await db.SaveChangesAsync();
        }
        await using (var sql = new NpgsqlConnection(connection))
        {
            await sql.OpenAsync();
            await using (var insert = new NpgsqlCommand($"INSERT INTO mode_filters (account_id, mode_id, required_chips, required_match, excluded_chips, id_verified_only, visitors, sort, updated_at) SELECT '{other}', mode_id, required_chips, required_match, excluded_chips, id_verified_only, visitors, sort, updated_at FROM mode_filters WHERE account_id = '{viewer}'", sql))
                await insert.ExecuteNonQueryAsync();
            await using (var read = new NpgsqlCommand($"SELECT detail_criteria::text FROM mode_filters WHERE account_id = '{other}'", sql))
                check("D472 existing filters default to no detail criteria", (string?)await read.ExecuteScalarAsync() == "[]");
            var refused = false;
            try { await using var bad = new NpgsqlCommand($"UPDATE mode_filters SET detail_criteria = '{{}}'::jsonb WHERE account_id = '{other}'", sql); await bad.ExecuteNonQueryAsync(); }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.CheckViolation) { refused = true; }
            check("D472 the database refuses detail criteria that aren't an array", refused);
        }
    }
}
