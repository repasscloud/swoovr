namespace Swoovr.Domain;

// D524 (issue 822, part of epic 820): turns place details from a provider (Google Places (New) first, issue 821) into
// Swoovr's own canonical address, phone parts and place kind. Provider-neutral and UI-independent: the provider client maps
// its response into PlaceSourceDetails and the admin import (issue 824) and place card (issue 823) read the result. Nothing
// here stores anything; whether a provider-derived value may be kept is decided by the release gate in epic 820.

/// <summary>One address component: its types (for example <c>route</c>, <c>locality</c>), long text and short text.</summary>
public sealed record PlaceAddressComponent(string? LongText, string? ShortText, IReadOnlyList<string>? Types);

/// <summary>
/// A provider's postal address (Google's <c>postalAddress</c>, shaped like google.type.PostalAddress). RegionCode is the
/// address's ISO 3166-1 alpha-2 country; it fills gaps only and never overrides the country component.
/// </summary>
public sealed record PlacePostalAddress(string? RegionCode, string? PostalCode, string? AdministrativeArea, string? Locality,
    string? Sublocality, IReadOnlyList<string>? AddressLines, string? LanguageCode = null);

/// <summary>What the provider said about a place, before Swoovr normalises it. Every part is optional.</summary>
public sealed record PlaceSourceDetails(
    string? Name,
    IReadOnlyList<PlaceAddressComponent>? Components,
    PlacePostalAddress? PostalAddress = null,
    string? FormattedAddress = null,
    double? Latitude = null,
    double? Longitude = null,
    string? InternationalPhone = null,
    string? NationalPhone = null,
    string? PrimaryType = null,
    IReadOnlyList<string>? Types = null);

/// <summary>
/// Swoovr's canonical structured address. Line1 is the street (number and route in the country's order); Line2 the unit,
/// floor or building; DependentLocality a village or district inside the post town (UK). Region is in the form the country
/// writes it (AU "SA", US "NY"; elsewhere the full name); RegionName is always the full name. Missing parts stay null.
/// </summary>
public sealed record CanonicalPlaceAddress(
    string? Line1,
    string? Line2,
    string? DependentLocality,
    string? Locality,
    string? Region,
    string? RegionName,
    string? Postcode,
    string CountryCode,
    double? Latitude,
    double? Longitude,
    string Display)
{
    public bool HasStreet => Line1 is not null;
}

/// <summary>
/// A phone number split for display and storage. E164 excludes the extension. AreaCode is set only where the numbering plan
/// has a geographic area code (from libphonenumber metadata); mobiles and non-geographic numbers have none. Subscriber is the
/// rest of the national number in the country's grouping. Type is a stable wire value (fixed-line, mobile, toll-free, ...).
/// </summary>
public sealed record PlacePhone(string E164, string CountryCallingCode, string? AreaCode, string Subscriber, string? Extension,
    string RegionCode, string Type, string International, string National);

/// <summary>Parses phone numbers; implemented in Infrastructure with libphonenumber-csharp (D524).</summary>
public interface IPlacePhoneNormalizer
{
    /// <summary>
    /// The number, or null when it can't be read as a valid number. An international form (+cc) is parsed as is;
    /// <paramref name="regionHint"/> (the place's country) is used only for a national form.
    /// </summary>
    PlacePhone? Normalize(string? number, string? regionHint);
}

/// <summary>How a kind was chosen: from the primary type, a secondary type, or the Venue fallback.</summary>
public enum PlaceKindSource { PrimaryType, SecondaryType, Fallback }

public sealed record PlaceKindSuggestion(SwoovrPlaceKind Kind, PlaceKindSource Source, string? MatchedType);

/// <summary>The normalised details: a suggestion for staff to review and edit (manual values always win).</summary>
public sealed record NormalizedPlaceDetails(string? Name, CanonicalPlaceAddress? Address, string? ProviderFormattedAddress,
    PlacePhone? Phone, PlaceKindSuggestion Kind);

/// <summary>D524: normalises provider place details. Reusable by the admin import, the re-run check and the partner portal.</summary>
public sealed class PlaceDetailsNormalizer(IPlacePhoneNormalizer phones)
{
    public NormalizedPlaceDetails Normalize(PlaceSourceDetails source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var address = PlaceAddressNormalizer.Normalize(source.Components, source.PostalAddress, source.Latitude, source.Longitude);
        var country = address?.CountryCode;
        // International form first: it carries its own country. The national form needs the place's country.
        var phone = phones.Normalize(source.InternationalPhone, country) ?? phones.Normalize(source.NationalPhone, country);
        return new(SwoovrPlacePolicy.Clean(source.Name), address, SwoovrPlacePolicy.Clean(source.FormattedAddress), phone,
            PlaceCategoryMapper.Map(source.PrimaryType, source.Types));
    }
}

/// <summary>
/// D524: builds the canonical address from components by type (never by position), with country-aware templates.
/// It never invents a part and never uses the council (administrative_area_level_2) as the suburb or town.
/// </summary>
public static class PlaceAddressNormalizer
{
    // Countries that write the street before the house number ("Musterstraße 12"); Spain adds a comma ("Calle de Alcalá, 42").
    static readonly HashSet<string> NumberAfterStreet = new(StringComparer.Ordinal)
    {
        "AR", "AT", "BA", "BE", "BR", "CH", "CL", "CO", "CZ", "DE", "DK", "EE", "FI", "GR", "HR", "HU", "IS", "IT", "LI", "LT", "LU",
        "LV", "MX", "NL", "NO", "PE", "PL", "PT", "RS", "SE", "SI", "SK", "TR", "UY", "ES",
    };

    // Countries whose postal line is "Postcode Town" (Europe and others); the region is not written.
    static readonly HashSet<string> PostcodeBeforeTown = new(StringComparer.Ordinal)
    {
        "AR", "AT", "BA", "BE", "CH", "CL", "CZ", "DE", "DK", "EE", "ES", "FI", "FR", "GR", "HR", "HU", "IS", "IT", "LI", "LT", "LU",
        "LV", "MX", "NL", "NO", "PL", "PT", "RS", "SE", "SI", "SK", "TR", "UY",
    };

    // Countries that write the region's short form ("Adelaide SA 5000", "New York, NY 10001").
    static readonly HashSet<string> ShortRegion = new(StringComparer.Ordinal) { "AU", "US", "CA", "BR", "MY" };

    // East Asian addresses have no street/number pair in the components; lines come from the postal address or the blocks.
    static readonly HashSet<string> BlockAddress = new(StringComparer.Ordinal) { "JP", "KR", "CN", "TW" };

    public static CanonicalPlaceAddress? Normalize(IReadOnlyList<PlaceAddressComponent>? components, PlacePostalAddress? postal,
        double? latitude = null, double? longitude = null)
    {
        var parts = (components ?? []).Where(c => c is not null).ToArray();
        string? Long(string type) => Find(parts, type) is { } c ? SwoovrPlacePolicy.Clean(c.LongText) ?? SwoovrPlacePolicy.Clean(c.ShortText) : null;
        string? Short(string type) => Find(parts, type) is { } c ? SwoovrPlacePolicy.Clean(c.ShortText) ?? SwoovrPlacePolicy.Clean(c.LongText) : null;

        // The country is the country component's ISO alpha-2 short text; the postal address's region code only fills a gap.
        var country = Iso2(Find(parts, "country")?.ShortText) ?? Iso2(postal?.RegionCode);
        if (country is null) return null;

        var postalLines = (postal?.AddressLines ?? []).Select(SwoovrPlacePolicy.Clean).OfType<string>().ToArray();
        var number = Long("street_number");
        var route = Long("route");
        var premise = Long("premise");
        string? line1;
        var rest = new List<string?>();
        var blocks = BlockAddress.Contains(country)
            ? new[] { "sublocality_level_2", "sublocality_level_3", "sublocality_level_4", "sublocality_level_5" }.Select(Long).OfType<string>()
                .Concat(premise is null ? [] : [premise]).ToArray()
            : [];
        var unitParts = new[] { Long("subpremise"), Long("floor"), Long("room") };
        var linesFromPostal = false;
        if (BlockAddress.Contains(country) && route is not null && number is not null)
        {
            // A road-name address (Korea's 도로명주소, some Japanese and Chinese streets): keep the street and its number.
            // Latin script writes "110 Sejong-daero"; the native script "세종대로 110". A building and any blocks (Korea's
            // reference dong) go to line 2.
            line1 = Latin([route, number]) ? $"{number} {route}" : $"{route} {number}";
            rest.AddRange(blocks.Where(b => b != premise));
        }
        else if (BlockAddress.Contains(country) && (postalLines.Length > 0 || blocks.Length > 0))
        {
            // Block-style (Japan's chōme-ban-gō): the postal address lines are authoritative (they already hold the blocks);
            // otherwise the blocks, largest first. A route without a number is kept in front of the blocks, never dropped.
            linesFromPostal = postalLines.Length > 0;
            line1 = postalLines.FirstOrDefault() ?? Join(" ", [route, Blocks(blocks)]);
            premise = null;
        }
        else if (route is not null)
        {
            line1 = number is null ? route
                : country == "ES" ? $"{route}, {number}"
                : NumberAfterStreet.Contains(country) ? $"{route} {number}"
                : $"{number} {route}";
        }
        else if (postalLines.Length > 0)
        {
            // No street component: the provider's postal lines (the street as the provider wrote it); a building goes to line 2.
            linesFromPostal = true;
            line1 = postalLines[0];
        }
        else
        {
            // No street at all: a named building. A lone house number is never a street (it would read as a whole address).
            line1 = premise;
            premise = null;
        }

        // Further postal lines (unit, floor, building as the provider wrote them): kept whenever line 1 came from the postal
        // lines, and otherwise when the components gave no unit, floor or room of their own (so a unit isn't written twice).
        if (postalLines.Length > 1 && (linesFromPostal || unitParts.All(u => u is null))) rest.AddRange(postalLines.Skip(1));

        // Address line 2: unit, floor, room and building name, as given (no "Unit"/"Level" is added), then the rest.
        // A building already written in the provider's postal line 1 isn't repeated.
        if (premise is not null && (premise == number || (linesFromPostal && line1!.Contains(premise, StringComparison.Ordinal)))) premise = null;
        rest.InsertRange(0, [.. unitParts, premise]);
        var line2 = Join(", ", rest.OfType<string>().Distinct(StringComparer.Ordinal).Where(s => s != line1).ToArray());

        // The town: the locality; the UK writes the post town. Sublocalities only when there is no locality. Never the council.
        var locality = Long("locality");
        var postTown = Long("postal_town");
        var sublocality = Long("sublocality_level_1") ?? Long("sublocality");
        string? town, dependent = null;
        if (country == "GB")
        {
            town = postTown ?? locality ?? SwoovrPlacePolicy.Clean(postal?.Locality);
            if (locality is not null && town != locality) dependent = locality;
        }
        else if (BlockAddress.Contains(country))
        {
            town = locality ?? sublocality ?? SwoovrPlacePolicy.Clean(postal?.Locality);
            if (locality is not null && sublocality is not null && sublocality != locality) dependent = sublocality;
        }
        else
            town = locality ?? postTown ?? sublocality ?? SwoovrPlacePolicy.Clean(postal?.Locality) ?? SwoovrPlacePolicy.Clean(postal?.Sublocality);

        var regionName = Long("administrative_area_level_1") ?? SwoovrPlacePolicy.Clean(postal?.AdministrativeArea);
        var region = ShortRegion.Contains(country) ? Short("administrative_area_level_1") ?? regionName : regionName;
        var postcode = Long("postal_code") ?? SwoovrPlacePolicy.Clean(postal?.PostalCode);
        if (country == "US" && postcode is not null && Long("postal_code_suffix") is { } suffix) postcode = $"{postcode}-{suffix}";

        double? lat = null, lon = null;
        if (latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180) (lat, lon) = (latitude, longitude);

        var display = Display(country, line1, line2, dependent, town, region, postcode);
        return new(line1, line2, dependent, town, region, regionName, postcode, country, lat, lon, display);
    }

    /// <summary>The one-line display address for the country's template. Missing parts are left out.</summary>
    public static string Display(string country, string? line1, string? line2, string? dependent, string? town, string? region, string? postcode)
    {
        var countryName = SwoovrPlacePolicy.CountryName(country);
        if (region is not null && string.Equals(region, town, StringComparison.OrdinalIgnoreCase)) region = null; // "Dubai", not "Dubai Dubai"
        if (BlockAddress.Contains(country) && !Latin([line1, line2, dependent, town, region]))
        {
            // Native script reads from large to small with no separators: postcode, region, town, district, street.
            // Korean separates the parts with spaces; Japanese and Chinese run them together.
            var native = string.Join(country == "KR" ? " " : "", new[] { region, town, dependent, line1 }.OfType<string>()) + (line2 is null ? "" : " " + line2);
            return Join(", ", [Join(" ", [postcode, native]), countryName]) ?? countryName;
        }
        string? postalLine = country switch
        {
            "GB" or "IE" => Join(" ", [town, postcode]),
            "US" or "CA" => Join(" ", [Join(", ", [town, region]), postcode]),
            "JP" or "KR" or "CN" or "TW" => Join(" ", [Join(", ", [dependent, town, region]), postcode]),
            _ when PostcodeBeforeTown.Contains(country) => Join(" ", [postcode, town]),
            _ => Join(" ", [town, region, postcode]),
        };
        var lead = BlockAddress.Contains(country) ? null : dependent;
        return Join(", ", [line1, line2, lead, postalLine, countryName]) ?? countryName;
    }

    /// <summary>
    /// The component of this type. Several with the same type (rare) are chosen by text, so a reordered array gives the
    /// same answer.
    /// </summary>
    static PlaceAddressComponent? Find(PlaceAddressComponent[] parts, string type) =>
        parts.Where(c => c.Types is { } types && types.Contains(type, StringComparer.Ordinal) && SwoovrPlacePolicy.Clean(c.LongText ?? c.ShortText) is not null)
            .OrderBy(c => c.LongText, StringComparer.Ordinal).ThenBy(c => c.ShortText, StringComparer.Ordinal).FirstOrDefault();

    /// <summary>Japanese blocks: "1-chōme-1-2" in Latin script, "１丁目１-２" in Japanese (no separator after 丁目).</summary>
    static string Blocks(string[] blocks)
    {
        var text = blocks[0];
        foreach (var block in blocks.Skip(1)) text += (Latin([text[^1].ToString()]) || !char.IsLetter(text[^1]) ? "-" : "") + block;
        return text;
    }

    static string? Iso2(string? value) =>
        SwoovrPlacePolicy.Clean(value) is { Length: 2 } code && code.All(char.IsAsciiLetter) ? code.ToUpperInvariant() : null;

    static string? Join(string separator, IEnumerable<string?> values)
    {
        var text = string.Join(separator, values.Where(v => !string.IsNullOrWhiteSpace(v)));
        return text.Length == 0 ? null : text;
    }

    /// <summary>True when every letter is Latin script (ASCII or Latin-1/Extended, including macrons such as "Chiyoda-ku").</summary>
    static bool Latin(IEnumerable<string?> values) =>
        values.OfType<string>().SelectMany(v => v).Where(char.IsLetter).All(c => c <= 'ɏ' || c is >= 'Ḁ' and <= 'ỿ');
}

/// <summary>
/// D524: suggests a Swoovr place kind from provider types (Google Places (New) Table A). The primary type wins when it maps;
/// otherwise the most specific kind any secondary type maps to (a fixed order, so the array's order doesn't matter); else
/// Venue. Generic types (establishment, point_of_interest, food, store) never override a specific one. Staff can always change it.
/// </summary>
public static class PlaceCategoryMapper
{
    static readonly HashSet<string> Generic = new(StringComparer.Ordinal)
    {
        "establishment", "point_of_interest", "food", "premise", "geocode", "street_address", "health", "finance", "place_of_worship",
        "political", "locality", "subpremise", "plus_code",
    };

    // "_park" types that aren't parks.
    static readonly HashSet<string> NotParks = new(StringComparer.Ordinal)
    {
        "car_park", "rv_park", "mobile_home_park", "trailer_park", "business_park", "industrial_park", "office_park", "technology_park", "science_park",
    };

    static readonly Dictionary<string, SwoovrPlaceKind> Exact = new(StringComparer.Ordinal)
    {
        ["cafe"] = SwoovrPlaceKind.Cafe, ["coffee_shop"] = SwoovrPlaceKind.Cafe, ["tea_house"] = SwoovrPlaceKind.Cafe, ["cat_cafe"] = SwoovrPlaceKind.Cafe,
        ["dog_cafe"] = SwoovrPlaceKind.Cafe, ["internet_cafe"] = SwoovrPlaceKind.Cafe, ["bakery"] = SwoovrPlaceKind.Cafe, ["juice_shop"] = SwoovrPlaceKind.Cafe,
        ["dessert_shop"] = SwoovrPlaceKind.Cafe, ["ice_cream_shop"] = SwoovrPlaceKind.Cafe, ["donut_shop"] = SwoovrPlaceKind.Cafe,

        ["bar"] = SwoovrPlaceKind.Bar, ["pub"] = SwoovrPlaceKind.Bar, ["wine_bar"] = SwoovrPlaceKind.Bar, ["cocktail_bar"] = SwoovrPlaceKind.Bar,
        ["lounge_bar"] = SwoovrPlaceKind.Bar, ["sports_bar"] = SwoovrPlaceKind.Bar, ["irish_pub"] = SwoovrPlaceKind.Bar, ["brewpub"] = SwoovrPlaceKind.Bar,
        ["brewery"] = SwoovrPlaceKind.Bar, ["winery"] = SwoovrPlaceKind.Bar, ["beer_garden"] = SwoovrPlaceKind.Bar, ["hookah_bar"] = SwoovrPlaceKind.Bar,
        ["night_club"] = SwoovrPlaceKind.Bar,

        ["restaurant"] = SwoovrPlaceKind.Restaurant, ["bar_and_grill"] = SwoovrPlaceKind.Restaurant, ["diner"] = SwoovrPlaceKind.Restaurant,
        ["steak_house"] = SwoovrPlaceKind.Restaurant, ["food_court"] = SwoovrPlaceKind.Restaurant, ["bistro"] = SwoovrPlaceKind.Restaurant,
        ["gastropub"] = SwoovrPlaceKind.Restaurant, ["meal_takeaway"] = SwoovrPlaceKind.Restaurant, ["meal_delivery"] = SwoovrPlaceKind.Restaurant,
        ["cafeteria"] = SwoovrPlaceKind.Restaurant, ["deli"] = SwoovrPlaceKind.Restaurant, ["pizzeria"] = SwoovrPlaceKind.Restaurant,

        ["park"] = SwoovrPlaceKind.Park, ["national_park"] = SwoovrPlaceKind.Park, ["state_park"] = SwoovrPlaceKind.Park, ["city_park"] = SwoovrPlaceKind.Park,
        ["dog_park"] = SwoovrPlaceKind.Park, ["garden"] = SwoovrPlaceKind.Park, ["botanical_garden"] = SwoovrPlaceKind.Park, ["playground"] = SwoovrPlaceKind.Park,
        ["picnic_ground"] = SwoovrPlaceKind.Park, ["hiking_area"] = SwoovrPlaceKind.Park, ["beach"] = SwoovrPlaceKind.Park, ["barbecue_area"] = SwoovrPlaceKind.Park,

        ["tourist_attraction"] = SwoovrPlaceKind.Landmark, ["historical_landmark"] = SwoovrPlaceKind.Landmark, ["historical_place"] = SwoovrPlaceKind.Landmark,
        ["monument"] = SwoovrPlaceKind.Landmark, ["cultural_landmark"] = SwoovrPlaceKind.Landmark, ["sculpture"] = SwoovrPlaceKind.Landmark,
        ["observation_deck"] = SwoovrPlaceKind.Landmark, ["plaza"] = SwoovrPlaceKind.Landmark, ["bridge"] = SwoovrPlaceKind.Landmark,

        ["event_venue"] = SwoovrPlaceKind.EventSpace, ["convention_center"] = SwoovrPlaceKind.EventSpace, ["banquet_hall"] = SwoovrPlaceKind.EventSpace,
        ["wedding_venue"] = SwoovrPlaceKind.EventSpace, ["community_center"] = SwoovrPlaceKind.EventSpace, ["cultural_center"] = SwoovrPlaceKind.EventSpace,
        ["auditorium"] = SwoovrPlaceKind.EventSpace, ["exhibition_center"] = SwoovrPlaceKind.EventSpace,

        ["movie_theater"] = SwoovrPlaceKind.Cinema, ["drive_in"] = SwoovrPlaceKind.Cinema,

        ["amusement_park"] = SwoovrPlaceKind.Entertainment, ["amusement_center"] = SwoovrPlaceKind.Entertainment, ["bowling_alley"] = SwoovrPlaceKind.Entertainment,
        ["casino"] = SwoovrPlaceKind.Entertainment, ["comedy_club"] = SwoovrPlaceKind.Entertainment, ["concert_hall"] = SwoovrPlaceKind.Entertainment,
        ["performing_arts_theater"] = SwoovrPlaceKind.Entertainment, ["opera_house"] = SwoovrPlaceKind.Entertainment, ["philharmonic_hall"] = SwoovrPlaceKind.Entertainment,
        ["amphitheatre"] = SwoovrPlaceKind.Entertainment, ["live_music_venue"] = SwoovrPlaceKind.Entertainment, ["karaoke"] = SwoovrPlaceKind.Entertainment,
        ["dance_hall"] = SwoovrPlaceKind.Entertainment, ["video_arcade"] = SwoovrPlaceKind.Entertainment, ["water_park"] = SwoovrPlaceKind.Entertainment,
        ["aquarium"] = SwoovrPlaceKind.Entertainment, ["zoo"] = SwoovrPlaceKind.Entertainment, ["wildlife_park"] = SwoovrPlaceKind.Entertainment,
        ["planetarium"] = SwoovrPlaceKind.Entertainment, ["escape_room"] = SwoovrPlaceKind.Entertainment, ["mini_golf_course"] = SwoovrPlaceKind.Entertainment,
        ["ferris_wheel"] = SwoovrPlaceKind.Entertainment, ["roller_coaster"] = SwoovrPlaceKind.Entertainment, ["event_space"] = SwoovrPlaceKind.EventSpace,

        ["gym"] = SwoovrPlaceKind.SportRecreation, ["fitness_center"] = SwoovrPlaceKind.SportRecreation, ["sports_club"] = SwoovrPlaceKind.SportRecreation,
        ["sports_complex"] = SwoovrPlaceKind.SportRecreation, ["sports_activity_location"] = SwoovrPlaceKind.SportRecreation, ["stadium"] = SwoovrPlaceKind.SportRecreation,
        ["arena"] = SwoovrPlaceKind.SportRecreation, ["athletic_field"] = SwoovrPlaceKind.SportRecreation, ["swimming_pool"] = SwoovrPlaceKind.SportRecreation,
        ["golf_course"] = SwoovrPlaceKind.SportRecreation, ["ice_skating_rink"] = SwoovrPlaceKind.SportRecreation, ["ski_resort"] = SwoovrPlaceKind.SportRecreation,
        ["tennis_court"] = SwoovrPlaceKind.SportRecreation, ["yoga_studio"] = SwoovrPlaceKind.SportRecreation, ["sports_coaching"] = SwoovrPlaceKind.SportRecreation,
        ["adventure_sports_center"] = SwoovrPlaceKind.SportRecreation, ["cycling_park"] = SwoovrPlaceKind.SportRecreation, ["skateboard_park"] = SwoovrPlaceKind.SportRecreation,
        ["climbing_gym"] = SwoovrPlaceKind.SportRecreation, ["marina"] = SwoovrPlaceKind.SportRecreation, ["fishing_pond"] = SwoovrPlaceKind.SportRecreation,

        ["museum"] = SwoovrPlaceKind.MuseumGallery, ["art_gallery"] = SwoovrPlaceKind.MuseumGallery, ["art_museum"] = SwoovrPlaceKind.MuseumGallery,
        ["history_museum"] = SwoovrPlaceKind.MuseumGallery, ["art_studio"] = SwoovrPlaceKind.MuseumGallery,

        ["shopping_mall"] = SwoovrPlaceKind.Shopping, ["market"] = SwoovrPlaceKind.Shopping, ["department_store"] = SwoovrPlaceKind.Shopping,
        ["store"] = SwoovrPlaceKind.Shopping, ["book_store"] = SwoovrPlaceKind.Shopping, ["clothing_store"] = SwoovrPlaceKind.Shopping,
        ["gift_shop"] = SwoovrPlaceKind.Shopping, ["farmers_market"] = SwoovrPlaceKind.Shopping, ["flea_market"] = SwoovrPlaceKind.Shopping,
    };

    // The more specific kind wins among secondary types: a cinema inside a mall is a cinema; a café that also serves meals is a café.
    static readonly SwoovrPlaceKind[] Specificity =
    [
        SwoovrPlaceKind.Cinema, SwoovrPlaceKind.MuseumGallery, SwoovrPlaceKind.SportRecreation, SwoovrPlaceKind.Bar, SwoovrPlaceKind.Cafe,
        SwoovrPlaceKind.Restaurant, SwoovrPlaceKind.Entertainment, SwoovrPlaceKind.EventSpace, SwoovrPlaceKind.Park, SwoovrPlaceKind.Landmark,
        SwoovrPlaceKind.Shopping,
    ];

    /// <summary>The kind for one provider type, or null for a generic or unknown type.</summary>
    public static SwoovrPlaceKind? KindFor(string? type)
    {
        if (SwoovrPlacePolicy.Clean(type)?.ToLowerInvariant() is not { } t || Generic.Contains(t)) return null;
        if (Exact.TryGetValue(t, out var kind)) return kind;
        // Table A's many cuisine and shop types: "thai_restaurant", "wine_store", "shoe_store". Food shops stay unknown.
        if (t.EndsWith("_restaurant", StringComparison.Ordinal)) return SwoovrPlaceKind.Restaurant;
        if (t.EndsWith("_museum", StringComparison.Ordinal)) return SwoovrPlaceKind.MuseumGallery;
        if (t.EndsWith("_bar", StringComparison.Ordinal) || t.EndsWith("_pub", StringComparison.Ordinal)) return SwoovrPlaceKind.Bar;
        if (t.EndsWith("_park", StringComparison.Ordinal) && !NotParks.Contains(t)) return SwoovrPlaceKind.Park;
        return null;
    }

    public static PlaceKindSuggestion Map(string? primaryType, IReadOnlyList<string>? types)
    {
        if (KindFor(primaryType) is { } primary) return new(primary, PlaceKindSource.PrimaryType, primaryType!.Trim().ToLowerInvariant());
        var matches = (types ?? []).Select(t => (Type: SwoovrPlacePolicy.Clean(t)?.ToLowerInvariant(), Kind: KindFor(t)))
            .Where(m => m.Kind is not null).ToArray();
        foreach (var kind in Specificity)
            if (matches.Where(m => m.Kind == kind).Select(m => m.Type!).Order(StringComparer.Ordinal).FirstOrDefault() is { } type)
                return new(kind, PlaceKindSource.SecondaryType, type);
        return new(SwoovrPlaceKind.Venue, PlaceKindSource.Fallback, null);
    }
}
