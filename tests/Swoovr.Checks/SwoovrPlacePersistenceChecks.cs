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
        var parkside = Place("Parkside Bar", "Norwood", kind: SwoovrPlaceKind.Bar);
        var claimed = Place("Fictional Grounds Kitchen", "Glenelg", SwoovrPlaceStatus.Claimed, SwoovrPlaceKind.Restaurant);
        claimed.ClaimedByVenueId = Guid.NewGuid();
        var retired = Place("Grounds Retired Café", "Adelaide", SwoovrPlaceStatus.Retired);
        var percent = Place("100% Fictional Café", "Prospect");
        await using (var db = new SwoovrDbContext(options))
        {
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
    }
}
