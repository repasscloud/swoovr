namespace Swoovr.Domain;

/// <summary>
/// D491 (issue 712, Q204.2 A): what kind of place a Swoovr place is. D524 (issue 822) appends five kinds; existing names and
/// positions never change (the column stores the name, so adding kinds needs no migration).
/// </summary>
public enum SwoovrPlaceKind { Cafe, Bar, Restaurant, Park, Venue, Landmark, EventSpace, Cinema, Entertainment, SportRecreation, MuseumGallery, Shopping }

/// <summary>
/// D491: Listed (added by Swoovr, teal mark), Claimed (a business runs it, violet mark), Retired (hidden from members;
/// meet-ups that used it keep their own copy of its name and address).
/// </summary>
public enum SwoovrPlaceStatus { Listed, Claimed, Retired }

/// <summary>
/// D491 (issue 712, Q204 A): a place staff add so members can pick it for a meet-up, with a real address for the card and
/// the calendar file. Not a GeoNames city (that's GeoCity, /api/places). Built to grow: a business claims it through the
/// venue portal later (ClaimedByVenueId, D531's approved claim), and Swoovr Offers will hang off it in their own record.
/// </summary>
public sealed class SwoovrPlace
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>PlaceNames.Key(Name): lower case, no accents, for search.</summary>
    public string NameKey { get; set; } = "";
    public SwoovrPlaceKind Kind { get; set; }
    public string AddressLine1 { get; set; } = "";
    public string? AddressLine2 { get; set; }
    public string Suburb { get; set; } = "";
    public string? SuburbKey { get; set; }
    public string? State { get; set; }
    public string? Postcode { get; set; }
    /// <summary>ISO 3166-1 alpha-2, upper case.</summary>
    public string CountryCode { get; set; } = "";
    /// <summary>The map point (WGS84). A public business address, never a member's location (D149 is about members).</summary>
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? Phone { get; set; }
    public string? Website { get; set; }
    // D528 (issue 823): structured details, all optional and independently sourced or staff-entered (never stored provider
    // data unless the epic 820 release gate approves it). Existing rows have none of them.
    /// <summary>A village or district inside the town (UK dependent locality), as D524's canonical address.</summary>
    public string? DependentLocality { get; set; }
    /// <summary>The state or region's full name ("South Australia") when State holds its short form.</summary>
    public string? RegionName { get; set; }
    /// <summary>The phone number's parts (D524, libphonenumber), set from Phone when it is a valid number; else all null.</summary>
    public string? PhoneE164 { get; set; }
    public string? PhoneCountryCode { get; set; }
    public string? PhoneAreaCode { get; set; }
    public string? PhoneSubscriber { get; set; }
    public string? PhoneExtension { get; set; }
    /// <summary>Usual weekly opening hours in the venue's local time; null when unknown.</summary>
    public PlaceOpeningHours? OpeningHours { get; set; }
    /// <summary>The venue's IANA time zone ("Australia/Adelaide"), chosen by staff; never inferred from a viewer.</summary>
    public string? TimeZone { get; set; }
    /// <summary>Relative price level; null is unknown (never free).</summary>
    public SwoovrPlacePriceLevel? PriceLevel { get; set; }
    public SwoovrPlaceStatus Status { get; set; }
    /// <summary>
    /// D531 (issue 826): the owning <see cref="VenueOrganisation"/>, a copy of the place's one approved <see cref="PlaceClaim"/>.
    /// Only the ownership service sets or clears it (with the claim, in one transaction); null is unclaimed.
    /// </summary>
    public Guid? ClaimedByVenueId { get; set; }
    public Guid AddedBy { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    public Guid UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    // D530 (issue 825): provider linkage, the last re-run check and per-field sources. Small internal metadata only.
    /// <summary>The Google Place ID this place is linked to (Google's Place ID storage exemption); unique where set.</summary>
    public string? GooglePlaceId { get; set; }
    /// <summary>When the provider was last asked about this place (a link or a re-run check), and what it said.</summary>
    public DateTimeOffset? LastCheckedAt { get; set; }
    public PlaceCheckOutcome? LastCheckOutcome { get; set; }
    /// <summary>Where each canonical field's value came from (PlaceProvenance.Fields); a field not listed is not known.</summary>
    public Dictionary<string, PlaceFieldSource>? FieldSources { get; set; }
    /// <summary>The row's version (PostgreSQL xmin): any change to the row moves it, so a stale re-run apply is refused.</summary>
    public uint Revision { get; set; }
}

public static class SwoovrPlacePolicy
{
    public const int NameMax = 120, LineMax = 120, SuburbMax = 80, StateMax = 80, PostcodeMax = 16, PhoneMax = 32, WebsiteMax = 200;
    public const int SearchMin = 2, SearchMax = 60, SearchLimit = 8, AdminLimit = 200;

    public static string Wire(SwoovrPlaceKind kind) => kind switch
    {
        SwoovrPlaceKind.Cafe => "cafe", SwoovrPlaceKind.Bar => "bar", SwoovrPlaceKind.Restaurant => "restaurant", SwoovrPlaceKind.Park => "park",
        SwoovrPlaceKind.Venue => "venue", SwoovrPlaceKind.Landmark => "landmark", SwoovrPlaceKind.EventSpace => "event-space",
        SwoovrPlaceKind.Cinema => "cinema", SwoovrPlaceKind.Entertainment => "entertainment", SwoovrPlaceKind.SportRecreation => "sport-recreation",
        SwoovrPlaceKind.MuseumGallery => "museum-gallery", SwoovrPlaceKind.Shopping => "shopping",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static SwoovrPlaceKind? Kind(string? value) => value switch
    {
        "cafe" => SwoovrPlaceKind.Cafe, "bar" => SwoovrPlaceKind.Bar, "restaurant" => SwoovrPlaceKind.Restaurant, "park" => SwoovrPlaceKind.Park,
        "venue" => SwoovrPlaceKind.Venue, "landmark" => SwoovrPlaceKind.Landmark, "event-space" => SwoovrPlaceKind.EventSpace,
        "cinema" => SwoovrPlaceKind.Cinema, "entertainment" => SwoovrPlaceKind.Entertainment, "sport-recreation" => SwoovrPlaceKind.SportRecreation,
        "museum-gallery" => SwoovrPlaceKind.MuseumGallery, "shopping" => SwoovrPlaceKind.Shopping, _ => null,
    };

    public static string Wire(SwoovrPlaceStatus status) => status.ToString().ToLowerInvariant();

    /// <summary>Members see listed and claimed places only, never retired ones.</summary>
    public static bool Visible(SwoovrPlaceStatus status) => status is SwoovrPlaceStatus.Listed or SwoovrPlaceStatus.Claimed;

    /// <summary>Trimmed text, or null when blank. Control characters are refused by Problem, not stripped.</summary>
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Why the details can't be saved, or null. Country is two letters; the map point is both or neither.</summary>
    public static string? Problem(string? name, string? kind, string? line1, string? line2, string? suburb, string? state, string? postcode, string? country,
        double? latitude, double? longitude, string? phone, string? website)
    {
        static bool Bad(string? value, int max, bool required) => Clean(value) is not { } text ? required : text.Length > max || text.Any(char.IsControl);
        if (Bad(name, NameMax, true)) return $"Give the place a name of up to {NameMax} characters.";
        if (Kind(kind) is null) return "Choose what kind of place it is.";
        if (Bad(line1, LineMax, true) || Bad(line2, LineMax, false)) return $"Give the street address, up to {LineMax} characters a line.";
        if (Bad(suburb, SuburbMax, true)) return $"Give the suburb or town, up to {SuburbMax} characters.";
        if (Bad(state, StateMax, false)) return $"Keep the state to {StateMax} characters.";
        if (Bad(postcode, PostcodeMax, false)) return $"Keep the postcode to {PostcodeMax} characters.";
        if (Clean(country) is not { Length: 2 } code || !code.All(char.IsAsciiLetter)) return "Choose the country (two letters, for example AU).";
        if (latitude.HasValue != longitude.HasValue) return "Give both latitude and longitude, or neither.";
        if (latitude is < -90 or > 90 || longitude is < -180 or > 180 || latitude is double.NaN || longitude is double.NaN) return "That map point isn't valid.";
        if (Bad(phone, PhoneMax, false) || (Clean(phone) is { } p && !p.All(c => char.IsAsciiDigit(c) || c is '+' or ' ' or '(' or ')' or '-')))
            return $"Give the phone number in digits, up to {PhoneMax} characters.";
        if (Bad(website, WebsiteMax, false)) return $"Keep the website to {WebsiteMax} characters.";
        if (Clean(website) is { } site && (!Uri.TryCreate(site, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo)))
            return "Give the website as an https:// address.";
        return null;
    }

    /// <summary>
    /// The one-line address for the meet-up card, the safety pre-fill and the calendar file (Q204.3 A): street lines, then
    /// "Suburb State Postcode", then the country's English name.
    /// </summary>
    public static string Address(string line1, string? line2, string suburb, string? state, string? postcode, string countryCode)
    {
        var town = string.Join(' ', new[] { suburb, state, postcode }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return string.Join(", ", new[] { line1, line2, town, CountryName(countryCode) }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    public static string Address(SwoovrPlace place) =>
        Address(place.AddressLine1, place.AddressLine2, place.Suburb, place.State, place.Postcode, place.CountryCode);

    public static string CountryName(string code)
    {
        try { return new System.Globalization.RegionInfo(code).EnglishName; }
        catch (ArgumentException) { return code.ToUpperInvariant(); }
    }
}
