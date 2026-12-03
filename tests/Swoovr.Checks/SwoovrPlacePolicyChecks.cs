using Swoovr.Domain;

// D491 (issue 712): what staff may save as a Swoovr place, and the address members see.
static class SwoovrPlacePolicyChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(bool value, string label) { if (!value) throw new Exception("Swoovr place policy: " + label); count++; }
        string? P(string? name = "The Grounds Café", string? kind = "cafe", string? line1 = "7 King St", string? line2 = null, string? suburb = "Adelaide", string? state = "SA",
            string? postcode = "5000", string? country = "AU", double? lat = null, double? lon = null, string? phone = null, string? web = null) =>
            SwoovrPlacePolicy.Problem(name, kind, line1, line2, suburb, state, postcode, country, lat, lon, phone, web);
        Check(P() is null, "a complete place saves");
        Check(P(name: " ") is not null && P(name: new string('a', SwoovrPlacePolicy.NameMax + 1)) is not null, "a name is required and bounded");
        Check(P(name: "Bad\u0007name") is not null, "control characters refused");
        Check(P(kind: "nightclub") is not null && P(kind: "event-space") is null && P(kind: "sport-recreation") is null, "only the known kinds (D524 adds five)");
        Check(P(line1: null) is not null && P(suburb: "") is not null, "street and suburb required");
        Check(P(country: "AUS") is not null && P(country: "1A") is not null && P(country: "nz") is null, "country is two letters");
        Check(P(lat: -34.9) is not null && P(lat: -91, lon: 0) is not null && P(lat: -34.9, lon: 138.6) is null, "map point: both or neither, in range");
        Check(P(phone: "+61 (8) 8000-0000") is null && P(phone: "call me") is not null, "phone in digits");
        Check(P(web: "http://example.test") is not null && P(web: "https://user@example.test") is not null && P(web: "https://example.test/cafe") is null, "website https only");
        foreach (var kind in Enum.GetValues<SwoovrPlaceKind>()) Check(SwoovrPlacePolicy.Kind(SwoovrPlacePolicy.Wire(kind)) == kind, $"{kind} round-trips");
        Check(SwoovrPlacePolicy.Clean("  7   King  St ") == "7 King St" && SwoovrPlacePolicy.Clean("   ") is null, "spaces tidied");
        Check(SwoovrPlacePolicy.Address("7 King St", "Level 2", "Adelaide", "SA", "5000", "AU") == "7 King St, Level 2, Adelaide SA 5000, Australia", "full address");
        Check(SwoovrPlacePolicy.Address("1 Queen St", null, "Auckland", null, null, "NZ") == "1 Queen St, Auckland, New Zealand", "missing parts left out");
        Check(SwoovrPlacePolicy.Visible(SwoovrPlaceStatus.Listed) && SwoovrPlacePolicy.Visible(SwoovrPlaceStatus.Claimed) && !SwoovrPlacePolicy.Visible(SwoovrPlaceStatus.Retired), "members never see retired");
        Console.WriteLine($"PASS: Swoovr place policy (D491, issue 712), {count} checks.");
    }
}
