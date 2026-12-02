using Swoovr.Contracts;
using Swoovr.Domain;

namespace Swoovr.Api.Places;

/// <summary>
/// D529 (issue 824): a found Google Maps preview as Swoovr form values, for staff to review in Admin › Places › Add a place.
/// The address, phone parts and kind come from D524's normaliser; weekly hours and price level are shaped as D528's details
/// and checked by the same rules a save uses. Time zones are never suggested (Google gives an offset, and D528 never infers a
/// zone from one). Nothing is stored here; saving what staff kept is the release gate in epic 820.
/// </summary>
public static class GooglePlacePrefills
{
    public static GooglePlacePrefill From(GooglePlaceDetails place, PlaceDetailsNormalizer normalizer)
    {
        var source = new PlaceSourceDetails(place.Name,
            place.AddressParts.Select(a => new PlaceAddressComponent(a.LongText, a.ShortText, a.Types)).ToList(),
            place.PostalAddress is { } postal ? new PlacePostalAddress(postal.RegionCode, postal.PostalCode, postal.AdministrativeArea, postal.Locality, postal.Sublocality, postal.AddressLines) : null,
            place.FormattedAddress, place.Latitude, place.Longitude, place.InternationalPhone, place.NationalPhone, place.PrimaryType, place.Types);
        var normal = normalizer.Normalize(source);
        var address = normal.Address;
        var phone = normal.Phone;
        // The phone field takes digits, spaces, + ( ) and -: the international grouping, or E.164 when there is an extension
        // (the field has no room for one).
        // The map point even when the address can't be built (D524 keeps only an in-range point).
        var (latitude, longitude) = address is { Latitude: { } la, Longitude: { } lo } ? (la, lo)
            : place is { Latitude: { } pla and >= -90 and <= 90, Longitude: { } plo and >= -180 and <= 180 } ? (pla, plo) : ((double?)null, (double?)null);
        var phoneText = phone is null ? null : phone.Extension is null ? phone.International : phone.E164;
        return new GooglePlacePrefill(
            Cap(normal.Name, SwoovrPlacePolicy.NameMax),
            SwoovrPlacePolicy.Wire(normal.Kind.Kind),
            normal.Kind.Source switch { PlaceKindSource.PrimaryType => "primary-type", PlaceKindSource.SecondaryType => "secondary-type", _ => "fallback" },
            Cap(address?.Line1, SwoovrPlacePolicy.LineMax), Cap(address?.Line2, SwoovrPlacePolicy.LineMax), Cap(address?.DependentLocality, PlaceDetailsPolicy.DependentLocalityMax),
            Cap(address?.Locality, SwoovrPlacePolicy.SuburbMax), Cap(address?.Region, SwoovrPlacePolicy.StateMax), Cap(address?.RegionName, PlaceDetailsPolicy.RegionNameMax),
            Cap(address?.Postcode, SwoovrPlacePolicy.PostcodeMax), address?.CountryCode, latitude, longitude,
            phoneText is { Length: <= SwoovrPlacePolicy.PhoneMax } ? phoneText : null,
            phone is null ? null : new SwoovrPlacePhone(phone.E164, phone.CountryCallingCode, phone.AreaCode, phone.Subscriber, phone.Extension),
            // Swoovr keeps https websites only (D491).
            place.Website is { Length: <= SwoovrPlacePolicy.WebsiteMax } site && site.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? site : null,
            Hours(place.OpeningPeriods),
            PriceLevel(place.PriceLevel));
    }

    /// <summary>Google's price level (PRICE_LEVEL_MODERATE …) as D528's wire value; anything else is unknown.</summary>
    public static string PriceLevel(string? google) => google switch
    {
        "PRICE_LEVEL_FREE" => "free",
        "PRICE_LEVEL_INEXPENSIVE" => "inexpensive",
        "PRICE_LEVEL_MODERATE" => "moderate",
        "PRICE_LEVEL_EXPENSIVE" => "expensive",
        "PRICE_LEVEL_VERY_EXPENSIVE" => "very-expensive",
        _ => "unknown",
    };

    /// <summary>
    /// Google's regular opening periods (day 0 = Sunday, local time) as D528's weekly hours. One period with no close is open
    /// around the clock every day. A weekday with no period is closed (Google leaves closed days out) once any period exists.
    /// An opening that ends at or after midnight is overnight; one from 00:00 to 00:00 the next day (or 23:59) is open 24
    /// hours. Periods spanning more than a day, or hours D528's rules refuse, give no hours (staff enter them).
    /// </summary>
    public static SwoovrPlaceHours? Hours(IReadOnlyList<GooglePlaceOpeningPeriod> periods)
    {
        if (periods.Count == 0) return null;
        if (periods.Count == 1 && periods[0] is { CloseDay: null, OpenHour: 0, OpenMinute: 0 })
            return new(Week.Select(d => new SwoovrPlaceDayHours(d, "open-24h")).ToList());
        var byDay = new Dictionary<int, List<SwoovrPlaceInterval>>();
        var allDay = new HashSet<int>();
        foreach (var p in periods.OrderBy(p => p.OpenDay).ThenBy(p => p.OpenHour).ThenBy(p => p.OpenMinute))
        {
            if (p.OpenDay is < 0 or > 6 || p.CloseDay is not { } closeDay || closeDay is < 0 or > 6 || p.CloseHour is not { } ch || p.CloseMinute is not { } cm) return null;
            var span = (closeDay - p.OpenDay + 7) % 7;
            var (opens, closes) = (p.OpenHour * 60 + p.OpenMinute, ch * 60 + cm);
            if (opens == 0 && ((span == 1 && closes == 0) || (span == 0 && closes >= 23 * 60 + 59))) { allDay.Add(p.OpenDay); continue; }
            if (span > 1 || (span == 1 && closes > opens) || (span == 0 && closes <= opens)) return null;
            if (!byDay.TryGetValue(p.OpenDay, out var list)) byDay[p.OpenDay] = list = [];
            list.Add(new SwoovrPlaceInterval(Text(opens), Text(closes), span == 1));
        }
        var days = Enumerable.Range(0, 7).Select(d => allDay.Contains(d) ? new SwoovrPlaceDayHours(Week[d], "open-24h")
            : byDay.TryGetValue(d, out var list) ? new SwoovrPlaceDayHours(Week[d], "open", list) : new SwoovrPlaceDayHours(Week[d], "closed")).ToList();
        var hours = new SwoovrPlaceHours(days);
        return SwoovrPlaceDetailsMapping.Hours(hours).Problem is null ? hours : null;
    }

    private static string Text(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";
    private static string? Cap(string? value, int max) => value is { } v && v.Length <= max ? v : null;

    /// <summary>Weekday wire names, Sunday = 0 as Google and .NET.</summary>
    private static readonly string[] Week = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];

    /// <summary>
    /// Saved places a new place may repeat (DEFAULT, the same rule as Needs attention): the same name (case and accents
    /// ignored) and the same suburb, or map points within 200 m. Retired places are included so staff can restore one
    /// instead of adding it again.
    /// </summary>
    /// <summary>At most this many possible duplicates are listed for one preview.</summary>
    public const int DuplicateLimit = 50;

    /// <summary>
    /// The query side of the duplicate rule (PR 872 review): the same name key and either the same suburb key or a map point
    /// inside a box around the preview's point a little wider than 200 m. <see cref="Duplicates"/> then applies the exact
    /// distance. The database narrows by suburb and place before any limit, so a chain's matching branch is always found.
    /// </summary>
    public static IQueryable<SwoovrPlace> Candidates(IQueryable<SwoovrPlace> places, GooglePlacePrefill prefill)
    {
        if (prefill.Name is not { } name || PlaceNames.Key(name) is not { Length: > 0 } nameKey) return places.Where(_ => false);
        var suburbKey = prefill.Suburb is { } s ? PlaceNames.Key(s) : null;
        var sameName = places.Where(p => p.NameKey == nameKey);
        if (prefill is { Latitude: { } lat, Longitude: { } lon })
        {
            var dLat = PlaceAttention.NearbyMetres * 1.1 / 111_320;
            var dLon = Math.Min(180, dLat / Math.Max(0.01, Math.Cos(lat * Math.PI / 180)));
            var (minLat, maxLat, minLon, maxLon) = (lat - dLat, lat + dLat, lon - dLon, lon + dLon);
            return sameName.Where(p => (suburbKey != null && p.SuburbKey == suburbKey)
                || (p.Latitude != null && p.Longitude != null && p.Latitude >= minLat && p.Latitude <= maxLat && p.Longitude >= minLon && p.Longitude <= maxLon))
                .OrderBy(p => p.Id);
        }
        return suburbKey is null ? places.Where(_ => false) : sameName.Where(p => p.SuburbKey == suburbKey).OrderBy(p => p.Id);
    }

    public static IEnumerable<SwoovrPlace> Duplicates(IEnumerable<SwoovrPlace> sameName, GooglePlacePrefill prefill) =>
        prefill.Name is not { } name ? [] : sameName.Where(p => PlaceAttention.SamePlace(PlaceNames.Key(name), prefill.Suburb is { } s ? PlaceNames.Key(s) : null,
            prefill.Latitude, prefill.Longitude, p.NameKey, p.SuburbKey, p.Latitude, p.Longitude));
}
