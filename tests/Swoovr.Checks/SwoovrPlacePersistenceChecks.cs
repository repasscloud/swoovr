using Microsoft.EntityFrameworkCore;
using Npgsql;
using Swoovr.Api.Places;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D491 (issue 712) on real PostgreSQL: Swoovr places save with their address and map point; the members' type-ahead finds
/// listed and claimed places by name (start of name first) or suburb, accents and case ignored, LIKE wildcards taken
/// literally, never retired places, and no more than SearchLimit. Fictional places only.
/// </summary>
static class SwoovrPlacePersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_places_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(original) { Database = name, Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(connection).Options;
            await using (var migrate = new SwoovrDbContext(options)) await migrate.Database.MigrateAsync();
            await RunAsync(options, check);
        }
        finally { await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync(); }
    }

    private static SwoovrPlace Place(string name, string suburb, SwoovrPlaceStatus status = SwoovrPlaceStatus.Listed, SwoovrPlaceKind kind = SwoovrPlaceKind.Cafe)
    {
        var now = DateTimeOffset.UtcNow; var staff = Guid.NewGuid();
        return new SwoovrPlace
        {
            Id = Guid.NewGuid(), Name = name, NameKey = PlaceNames.Key(name), Kind = kind, AddressLine1 = "7 Fictional St", Suburb = suburb, SuburbKey = PlaceNames.Key(suburb),
            State = "SA", Postcode = "5000", CountryCode = "AU", Status = status, AddedBy = staff, AddedAt = now, UpdatedBy = staff, UpdatedAt = now,
        };
    }

    private static async Task RunAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var grounds = Place("The Grounds Café", "Adelaide");
        grounds.Latitude = -34.9285; grounds.Longitude = 138.6007; grounds.Phone = "+61 8 0000 0000"; grounds.Website = "https://grounds.example.test";
        // D528 (issue 823): the structured details on a fictional place; parkside keeps none (an existing row's shape).
        grounds.DependentLocality = "East End"; grounds.RegionName = "South Australia"; grounds.TimeZone = "Australia/Adelaide"; grounds.PriceLevel = SwoovrPlacePriceLevel.Moderate;
        (grounds.PhoneE164, grounds.PhoneCountryCode, grounds.PhoneAreaCode, grounds.PhoneSubscriber, grounds.PhoneExtension) = ("+61882125511", "+61", "8", "8212 5511", null);
        grounds.OpeningHours = PlaceDetailsChecks.TwoKw();
        var parkside = Place("Parkside Bar", "Norwood", kind: SwoovrPlaceKind.Bar);
        var claimed = Place("Fictional Grounds Kitchen", "Glenelg", SwoovrPlaceStatus.Claimed, SwoovrPlaceKind.Restaurant);
        // D531 (issue 826): the hook names a real organisation (foreign key); ownership itself is in PlaceOwnershipPersistenceChecks.
        var owner = new VenueOrganisation { Id = Guid.NewGuid(), Name = "Fictional Kitchen Group", NameKey = PlaceNames.Key("Fictional Kitchen Group"), CreatedAt = DateTimeOffset.UtcNow, CreatedBy = Guid.NewGuid() };
        claimed.ClaimedByVenueId = owner.Id;
        var retired = Place("Grounds Retired Café", "Adelaide", SwoovrPlaceStatus.Retired);
        var percent = Place("100% Fictional Café", "Prospect");
        await using (var db = new SwoovrDbContext(options))
        {
            db.VenueOrganisations.Add(owner);
            db.SwoovrPlaces.AddRange(grounds, parkside, claimed, retired, percent);
            for (var i = 0; i < SwoovrPlacePolicy.SearchLimit + 3; i++) db.SwoovrPlaces.Add(Place($"Fictional Spot {i:00}", "Unley"));
            await db.SaveChangesAsync();
        }
        await using (var db = new SwoovrDbContext(options))
        {
            var saved = await db.SwoovrPlaces.AsNoTracking().SingleAsync(p => p.Id == grounds.Id);
            check("place: saves name, kind, status, map point and contact", saved is { Name: "The Grounds Café", Kind: SwoovrPlaceKind.Cafe, Status: SwoovrPlaceStatus.Listed, CountryCode: "AU",
                Latitude: -34.9285, Longitude: 138.6007, Phone: "+61 8 0000 0000", Website: "https://grounds.example.test" });
            check("place: one-line address for the card and the calendar",
                SwoovrPlacePolicy.Address(saved) == "7 Fictional St, Adelaide SA 5000, Australia");
            check("details: phone parts, time zone, price level and address parts saved", saved is { PhoneE164: "+61882125511", PhoneCountryCode: "+61", PhoneAreaCode: "8",
                PhoneSubscriber: "8212 5511", PhoneExtension: null, TimeZone: "Australia/Adelaide", PriceLevel: SwoovrPlacePriceLevel.Moderate, DependentLocality: "East End", RegionName: "South Australia" });
            check("details: weekly hours round-trip (2KW overnight Friday)", saved.OpeningHours is { Days.Count: 7 } hours
                && PlaceHoursJson.Write(hours) == PlaceHoursJson.Write(PlaceDetailsChecks.TwoKw())
                && hours.Days.Single(d => d.Day == DayOfWeek.Friday).Intervals is [{ NextDay: true } friday] && friday.Closes == new TimeOnly(2, 0));
            var bare = await db.SwoovrPlaces.AsNoTracking().SingleAsync(p => p.Id == parkside.Id);
            check("details: a place without them keeps working (all null, unknown price)", bare is { OpeningHours: null, TimeZone: null, PriceLevel: null, PhoneE164: null, DependentLocality: null }
                && PlaceDetailsPolicy.Wire(bare.PriceLevel) == "unknown");
            var card = SwoovrPlaceDetailsMapping.Details(bare, DateTimeOffset.UtcNow);
            check("details: the card of a place without them hides them", card is { Hours: null, TimeZone: null, Today: null, PriceLevel: "unknown", PhoneParts: null });
            var stored = db.Database.SqlQueryRaw<string>("SELECT jsonb_typeof(opening_hours) AS \"Value\" FROM swoovr_places WHERE id = {0}", grounds.Id).AsEnumerable().Single();
            var price = db.Database.SqlQueryRaw<string>("SELECT price_level AS \"Value\" FROM swoovr_places WHERE id = {0}", grounds.Id).AsEnumerable().Single();
            check("details: hours are a jsonb object, price stored by name", stored == "object" && price == "Moderate");
            check("details: the card reads the saved place (country order address, today in the venue zone)",
                SwoovrPlaceDetailsMapping.Details(saved, new DateTimeOffset(2026, 12, 4, 20, 0, 0, TimeSpan.Zero)) is { PriceLevel: "moderate", TimeZone: "Australia/Adelaide", Today.Date: "2026-12-05" } d
                && d.Address == "7 Fictional St, East End, Adelaide SA 5000, Australia");
            check("place: claimed keeps the venue hook", (await db.SwoovrPlaces.AsNoTracking().SingleAsync(p => p.Id == claimed.Id)).ClaimedByVenueId == claimed.ClaimedByVenueId);

            async Task<List<Guid>> Find(string text) => await SwoovrPlaceEndpoints.MemberSearch(db, PlaceNames.Key(text)).Select(p => p.Id).ToListAsync();
            var groundsHits = await Find("GROUNDS");
            check("search: case and accents ignored, contained in the name", groundsHits.Contains(grounds.Id) && groundsHits.Contains(claimed.Id));
            check("search: retired places are never offered", !groundsHits.Contains(retired.Id));
            check("search: claimed places are offered", groundsHits.Contains(claimed.Id));
            var prefix = await Find("fictional");
            check("search: names starting with the text come first", prefix.Count > 0 && prefix[0] != percent.Id && prefix.Contains(claimed.Id));
            check("search: at most SearchLimit results", prefix.Count == SwoovrPlacePolicy.SearchLimit);
            check("search: by suburb", (await Find("norwood")).SequenceEqual([parkside.Id]));
            check("search: cafe matches café", (await Find("grounds cafe")).SequenceEqual([grounds.Id]));
            check("search: % is literal", (await Find("100%")).SequenceEqual([percent.Id]) && (await Find("x%")).Count == 0);
            check("search: _ is literal", (await Find("fictional_spot")).Count == 0);
        }

        // ---- D530 (issue 825): provider linkage, last check, per-field sources and the row version ----
        await using (var db = new SwoovrDbContext(options))
        {
            var linked = await db.SwoovrPlaces.SingleAsync(p => p.Id == grounds.Id);
            (linked.GooglePlaceId, linked.LastCheckedAt, linked.LastCheckOutcome) = ("ChIJFictionalGrounds", DateTimeOffset.UtcNow, PlaceCheckOutcome.Changed);
            linked.FieldSources = new() { ["name"] = PlaceFieldSource.Manual, ["address"] = PlaceFieldSource.ProviderPrefillApproved };
            await db.SaveChangesAsync();
        }
        await using (var db = new SwoovrDbContext(options))
        {
            var saved = await db.SwoovrPlaces.AsNoTracking().SingleAsync(p => p.Id == grounds.Id);
            check("link: Place ID, check outcome and sources saved", saved is { GooglePlaceId: "ChIJFictionalGrounds", LastCheckOutcome: PlaceCheckOutcome.Changed, LastCheckedAt: not null }
                && saved.FieldSources is { Count: 2 } sources && sources["address"] == PlaceFieldSource.ProviderPrefillApproved);
            var raw = db.Database.SqlQueryRaw<string>("SELECT field_sources::text || '|' || last_check_outcome AS \"Value\" FROM swoovr_places WHERE id = {0}", grounds.Id).AsEnumerable().Single();
            check("link: sources are a jsonb object of source words; the outcome is stored by name",
                raw == "{\"name\": \"manual\", \"address\": \"provider-prefill-approved\"}|Changed");
            var bare = await db.SwoovrPlaces.AsNoTracking().SingleAsync(p => p.Id == parkside.Id);
            check("link: an existing place keeps no link, check or sources", bare is { GooglePlaceId: null, LastCheckedAt: null, LastCheckOutcome: null, FieldSources: null } && bare.Revision != 0);
            var index = db.Database.SqlQueryRaw<string>("SELECT indexdef AS \"Value\" FROM pg_indexes WHERE indexname = 'ix_swoovr_places_google_place_id'").AsEnumerable().Single();
            check("link: the Place ID index is unique where set", index.Contains("UNIQUE", StringComparison.Ordinal) && index.Contains("WHERE (google_place_id IS NOT NULL)", StringComparison.Ordinal));
            check("link: many places without a Place ID", await db.SwoovrPlaces.CountAsync(p => p.GooglePlaceId == null) > 1);
        }
        await using (var db = new SwoovrDbContext(options))
        {
            var other = await db.SwoovrPlaces.SingleAsync(p => p.Id == parkside.Id);
            other.GooglePlaceId = "ChIJFictionalGrounds";
            var refused = false;
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: "23505", ConstraintName: "ix_swoovr_places_google_place_id" }) { refused = true; }
            check("link: one Swoovr place per Google Place ID", refused);
        }
        // Concurrency: two staff load the place; the first save moves the row version, the second is refused.
        await using (var first = new SwoovrDbContext(options))
        await using (var second = new SwoovrDbContext(options))
        {
            var a = await first.SwoovrPlaces.SingleAsync(p => p.Id == grounds.Id);
            var b = await second.SwoovrPlaces.SingleAsync(p => p.Id == grounds.Id);
            var loaded = a.Revision;
            check("revision: both load the same row version", loaded == b.Revision && loaded != 0);
            a.Name = "The Grounds Café (first)";
            await first.SaveChangesAsync();
            check("revision: a save moves the row version", a.Revision != loaded);
            b.Name = "The Grounds Café (second)";
            var stale = false;
            try { await second.SaveChangesAsync(); }
            catch (DbUpdateConcurrencyException) { stale = true; }
            check("revision: a stale save is refused", stale);
            await using var fresh = new SwoovrDbContext(options);
            check("revision: the first save stands", (await fresh.SwoovrPlaces.AsNoTracking().SingleAsync(p => p.Id == grounds.Id)).Name == "The Grounds Café (first)");
        }
    }
}
