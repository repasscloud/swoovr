using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Swoovr.Contracts;
using Swoovr.Domain;

namespace Swoovr.Api.Places;

/// <summary>
/// D530 (issue 825): a manual re-run check of a linked place. It compares the place's saved canonical fields with what the
/// provider gives now (as D529's prefill: D524's normaliser and D528's shapes), works out the check outcome, and applies the
/// fields staff opt in to. Nothing here is stored except by the endpoint: the outcome, the time, the applied fields (under
/// the epic 820 approval) and their source word. The comparison itself is transient.
/// </summary>
public static class PlaceRechecks
{
    /// <summary>A map point further than this from the saved one is a different value (staff may take it).</summary>
    public const double MapPointMetres = 50;
    /// <summary>Further than this (D529's duplicate distance), the check outcome is moved.</summary>
    public const double MovedMetres = PlaceAttention.NearbyMetres;

    /// <summary>The saved place as form values (the same shape as a provider prefill), for the side-by-side comparison.</summary>
    public static GooglePlacePrefill Current(SwoovrPlace p) => new(p.Name, SwoovrPlacePolicy.Wire(p.Kind), "saved", p.AddressLine1, p.AddressLine2, p.DependentLocality,
        p.Suburb, p.State, p.RegionName, p.Postcode, p.CountryCode, p.Latitude, p.Longitude, p.Phone, SwoovrPlaceDetailsMapping.Phone(p), p.Website,
        SwoovrPlaceDetailsMapping.Wire(p.OpeningHours), PlaceDetailsPolicy.Wire(p.PriceLevel));

    /// <summary>Whether the provider gave a usable value for a field (a field it left out keeps the saved value).</summary>
    public static bool Has(GooglePlacePrefill v, string field) => field switch
    {
        PlaceProvenance.Name => !string.IsNullOrWhiteSpace(v.Name),
        PlaceProvenance.Kind => true,
        PlaceProvenance.Address => !string.IsNullOrWhiteSpace(v.AddressLine1) && !string.IsNullOrWhiteSpace(v.Suburb) && v.Country is { Length: 2 },
        PlaceProvenance.MapPoint => v.Latitude is not null && v.Longitude is not null,
        PlaceProvenance.Phone => !string.IsNullOrWhiteSpace(v.Phone),
        PlaceProvenance.Website => !string.IsNullOrWhiteSpace(v.Website),
        PlaceProvenance.Hours => v.Hours is { Days.Count: > 0 },
        PlaceProvenance.PriceLevel => v.PriceLevel is { Length: > 0 } and not "unknown",
        _ => false,
    };

    /// <summary>Whether the provider's value differs from the saved one. Only the parts the provider gives are compared.</summary>
    public static bool Differs(SwoovrPlace p, GooglePlacePrefill v, string field)
    {
        if (!Has(v, field)) return false;
        static bool Text(string? a, string? b) => !string.Equals(SwoovrPlacePolicy.Clean(a), SwoovrPlacePolicy.Clean(b), StringComparison.Ordinal);
        return field switch
        {
            PlaceProvenance.Name => Text(p.Name, v.Name),
            PlaceProvenance.Kind => SwoovrPlacePolicy.Wire(p.Kind) != v.Kind,
            PlaceProvenance.Address => AddressParts.Any(a => a.Differs(p, v)),
            PlaceProvenance.MapPoint => Distance(p, v) is not { } metres || metres > MapPointMetres,
            PlaceProvenance.Phone => v.PhoneParts is { } parts && p.PhoneE164 is { } saved ? parts.E164 != saved || parts.Extension != p.PhoneExtension : Text(p.Phone, v.Phone),
            PlaceProvenance.Website => !SameWebsite(p.Website, v.Website),
            PlaceProvenance.Hours => HoursText(SwoovrPlaceDetailsMapping.Wire(p.OpeningHours)) != HoursText(SwoovrPlaceDetailsMapping.Wire(SwoovrPlaceDetailsMapping.Hours(v.Hours).Hours)),
            PlaceProvenance.PriceLevel => PlaceDetailsPolicy.Wire(p.PriceLevel) != v.PriceLevel,
            _ => false,
        };
    }

    /// <summary>
    /// One part of the address. The comparison and Apply both use this one list (PR 879 review), so every part a check can
    /// write is also compared, and nothing is compared that a check can't write. Required parts are always given when the
    /// address is (see <see cref="Has"/>); an optional part the provider left out keeps the saved value and is no difference.
    /// </summary>
    public sealed record AddressPart(string Name, Func<SwoovrPlace, string?> Saved, Func<GooglePlacePrefill, string?> Given, Action<SwoovrPlace, string?> Set,
        bool Required = false, bool AnyCase = false)
    {
        public bool Differs(SwoovrPlace p, GooglePlacePrefill v) => (Required || Given(v) is not null)
            && !string.Equals(SwoovrPlacePolicy.Clean(Saved(p)), SwoovrPlacePolicy.Clean(Given(v)), AnyCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        public void Apply(SwoovrPlace p, GooglePlacePrefill v) { if (Required || Given(v) is not null) Set(p, SwoovrPlacePolicy.Clean(Given(v))); }
    }

    /// <summary>The address parts a check compares and may write.</summary>
    public static readonly IReadOnlyList<AddressPart> AddressParts =
    [
        new("address-line-1", p => p.AddressLine1, v => v.AddressLine1, (p, x) => p.AddressLine1 = x!, Required: true),
        new("address-line-2", p => p.AddressLine2, v => v.AddressLine2, (p, x) => p.AddressLine2 = x),
        new("dependent-locality", p => p.DependentLocality, v => v.DependentLocality, (p, x) => p.DependentLocality = x),
        new("suburb", p => p.Suburb, v => v.Suburb, (p, x) => p.Suburb = x!, Required: true),
        new("state", p => p.State, v => v.State, (p, x) => p.State = x),
        new("region-name", p => p.RegionName, v => v.RegionName, (p, x) => p.RegionName = x),
        new("postcode", p => p.Postcode, v => v.Postcode, (p, x) => p.Postcode = x, AnyCase: true),
        new("country", p => p.CountryCode, v => v.Country, (p, x) => p.CountryCode = x!.ToUpperInvariant(), Required: true, AnyCase: true),
    ];

    /// <summary>Metres between the saved and the provider's map point; null when either is missing.</summary>
    public static double? Distance(SwoovrPlace p, GooglePlacePrefill v) =>
        p is { Latitude: { } a1, Longitude: { } o1 } && v is { Latitude: { } a2, Longitude: { } o2 } ? PlaceAttention.Metres(a1, o1, a2, o2) : null;

    private static string HoursText(SwoovrPlaceHours? hours) => hours is null ? "" : JsonSerializer.Serialize(hours);

    /// <summary>
    /// The comparison rows. A field is selectable when the provider gave a different value and the saved value isn't
    /// partner-supplied (a partner's values are kept; the partner portal owns them). Manual values are selectable but never
    /// taken unless staff tick that field.
    /// </summary>
    public static List<SwoovrPlaceCheckField> Fields(SwoovrPlace p, GooglePlacePrefill v, string? providerPlaceId)
    {
        var rows = new List<SwoovrPlaceCheckField>();
        foreach (var field in PlaceProvenance.Fields)
        {
            var source = p.FieldSources?.TryGetValue(field, out var s) == true ? PlaceProvenance.Wire(s) : null;
            var partner = source == "partner";
            if (!Has(v, field)) { rows.Add(new(field, source, false, false, "no-value")); continue; }
            var differs = Differs(p, v, field);
            rows.Add(new(field, source, differs, differs && !partner, !differs ? "same" : partner ? "partner" : null));
        }
        if (providerPlaceId is not null && providerPlaceId != p.GooglePlaceId && PlaceProvenance.ValidPlaceId(providerPlaceId))
            rows.Add(new(PlaceProvenance.PlaceId, null, true, true, null));
        return rows;
    }

    /// <summary>
    /// The check outcome of a found place: closed (the provider says it has closed, for now or for good), else moved (its map
    /// point is more than 200 m away, or the provider gives it a different Place ID), else changed (a field other than the
    /// kind differs: the kind is Swoovr's own category and only a suggestion), else unchanged.
    /// </summary>
    public static PlaceCheckOutcome Outcome(SwoovrPlace p, GooglePlacePrefill v, string? businessStatus, string? providerPlaceId)
    {
        if (businessStatus is "CLOSED_PERMANENTLY" or "CLOSED_TEMPORARILY") return PlaceCheckOutcome.Closed;
        if ((providerPlaceId is not null && p.GooglePlaceId is not null && providerPlaceId != p.GooglePlaceId) || Distance(p, v) > MovedMetres) return PlaceCheckOutcome.Moved;
        return PlaceProvenance.Fields.Any(f => f != PlaceProvenance.Kind && Differs(p, v, f)) ? PlaceCheckOutcome.Changed : PlaceCheckOutcome.Unchanged;
    }

    /// <summary>The outcome a provider failure is recorded as (null: nothing was asked, nothing is recorded).</summary>
    public static PlaceCheckOutcome? Failure(PlaceLookupStatus status) => status switch
    {
        PlaceLookupStatus.NotFound or PlaceLookupStatus.InvalidUrl or PlaceLookupStatus.Ambiguous => PlaceCheckOutcome.NotFound,
        PlaceLookupStatus.Quota => PlaceCheckOutcome.Quota,
        PlaceLookupStatus.UpstreamError or PlaceLookupStatus.Timeout => PlaceCheckOutcome.Error,
        _ => null,
    };

    public static string Message(PlaceCheckOutcome outcome) => outcome switch
    {
        PlaceCheckOutcome.Found => "Linked to Google Maps.",
        PlaceCheckOutcome.Unchanged => "Google Maps has the same details as Swoovr.",
        PlaceCheckOutcome.Changed => "Google Maps has different details. Choose any you want to take; nothing changes until you apply them.",
        PlaceCheckOutcome.Closed => "Google Maps says this place has closed. Swoovr hasn't changed it: retire it yourself if it has.",
        PlaceCheckOutcome.Moved => "Google Maps places it somewhere else now. Check the address and map point before you take anything.",
        PlaceCheckOutcome.NotFound => "Google Maps no longer finds this place. Swoovr hasn't changed it: check it, then link it again or retire it.",
        PlaceCheckOutcome.Quota => "Google Maps' usage limit has been reached. Try the check again later.",
        _ => "Google Maps didn't answer properly. Try the check again later.",
    };

    /// <summary>
    /// Identifies the provider's answer (its Place ID, status and suggested values) without keeping it: an apply quotes it and
    /// is refused when the provider now says something else. A hash, never stored.
    /// </summary>
    public static string Fingerprint(string? providerPlaceId, string? businessStatus, GooglePlacePrefill proposed)
    {
        var json = JsonSerializer.Serialize(new { providerPlaceId, businessStatus, proposed });
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..43].Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Takes the provider's value for one field. Optional address parts the provider leaves out keep the saved part.</summary>
    public static void Apply(SwoovrPlace p, GooglePlacePrefill v, string field, string? providerPlaceId, IPlacePhoneNormalizer phones)
    {
        switch (field)
        {
            case PlaceProvenance.Name:
                p.Name = SwoovrPlacePolicy.Clean(v.Name)!;
                p.NameKey = PlaceNames.Key(p.Name);
                break;
            case PlaceProvenance.Kind:
                p.Kind = SwoovrPlacePolicy.Kind(v.Kind) ?? p.Kind;
                break;
            case PlaceProvenance.Address:
                foreach (var part in AddressParts) part.Apply(p, v);
                p.SuburbKey = PlaceNames.Key(p.Suburb);
                break;
            case PlaceProvenance.MapPoint:
                (p.Latitude, p.Longitude) = (v.Latitude, v.Longitude);
                break;
            case PlaceProvenance.Phone:
                p.Phone = SwoovrPlacePolicy.Clean(v.Phone);
                break;
            case PlaceProvenance.Website:
                p.Website = SwoovrPlacePolicy.Clean(v.Website);
                break;
            case PlaceProvenance.Hours:
                p.OpeningHours = SwoovrPlaceDetailsMapping.Hours(v.Hours).Hours ?? p.OpeningHours;
                break;
            case PlaceProvenance.PriceLevel:
                if (PlaceDetailsPolicy.TryPriceLevel(v.PriceLevel, out var level) && level is not null) p.PriceLevel = level;
                break;
            case PlaceProvenance.PlaceId:
                p.GooglePlaceId = providerPlaceId;
                break;
        }
        // The phone's parts always follow the saved number and country (D528). The phone field has no room for an extension
        // (PR 879 review): a taken phone keeps the provider's structured extension, and any other change keeps the saved one
        // while the number itself is the same.
        var extension = field == PlaceProvenance.Phone ? v.PhoneParts?.Extension : p.PhoneExtension;
        var number = field == PlaceProvenance.Phone ? v.PhoneParts?.E164 : p.PhoneE164;
        SetPhone(p, phones, number, extension);
    }

    /// <summary>
    /// Sets a place's phone parts from its saved number and country. libphonenumber reads no extension from the phone field
    /// (it allows digits, spaces, + ( ) and - only), so an extension already known for the same number is kept.
    /// </summary>
    /// <summary>The longest phone extension kept (the column holds 16).</summary>
    public const int PhoneExtensionMax = 16;

    public static void SetPhone(SwoovrPlace p, IPlacePhoneNormalizer phones, string? knownE164, string? knownExtension)
    {
        var phone = phones.Normalize(p.Phone, p.CountryCode);
        var extension = phone?.Extension ?? (phone is not null && phone.E164 == knownE164 ? knownExtension : null);
        (p.PhoneE164, p.PhoneCountryCode, p.PhoneAreaCode, p.PhoneSubscriber, p.PhoneExtension) = (phone?.E164, phone?.CountryCallingCode, phone?.AreaCode, phone?.Subscriber, extension);
    }

    /// <summary>
    /// Two website addresses are the same when their scheme and host match in any case (both are case-insensitive) and the
    /// rest (port, path, query, fragment) matches exactly, apart from a trailing slash (PR 879 review: paths are case-sensitive).
    /// </summary>
    public static bool SameWebsite(string? a, string? b)
    {
        if (a is null || b is null) return a == b;
        if (!Uri.TryCreate(a.Trim(), UriKind.Absolute, out var x) || !Uri.TryCreate(b.Trim(), UriKind.Absolute, out var y))
            return string.Equals(a.Trim(), b.Trim(), StringComparison.Ordinal);
        static string Rest(Uri u) => u.GetComponents(UriComponents.Path | UriComponents.Query | UriComponents.Fragment, UriFormat.UriEscaped).TrimEnd('/');
        return string.Equals(x.Scheme, y.Scheme, StringComparison.OrdinalIgnoreCase) && string.Equals(x.IdnHost, y.IdnHost, StringComparison.OrdinalIgnoreCase)
            && x.Port == y.Port && string.Equals(Rest(x), Rest(y), StringComparison.Ordinal);
    }

    /// <summary>The canonical fields whose saved value differs between two snapshots of a place (for per-field sources on a staff save).</summary>
    public static IEnumerable<string> Changed(GooglePlacePrefill before, SwoovrPlace after) =>
        PlaceProvenance.Fields.Where(f => f switch
        {
            PlaceProvenance.Name => before.Name != after.Name,
            PlaceProvenance.Kind => before.Kind != SwoovrPlacePolicy.Wire(after.Kind),
            PlaceProvenance.Address => before.AddressLine1 != after.AddressLine1 || before.AddressLine2 != after.AddressLine2 || before.Suburb != after.Suburb
                || before.State != after.State || before.Postcode != after.Postcode || before.Country != after.CountryCode
                || before.DependentLocality != after.DependentLocality || before.RegionName != after.RegionName,
            PlaceProvenance.MapPoint => before.Latitude != after.Latitude || before.Longitude != after.Longitude,
            PlaceProvenance.Phone => before.Phone != after.Phone || before.PhoneParts?.Extension != after.PhoneExtension,
            PlaceProvenance.Website => before.Website != after.Website,
            PlaceProvenance.Hours => HoursText(before.Hours) != HoursText(SwoovrPlaceDetailsMapping.Wire(after.OpeningHours)),
            PlaceProvenance.PriceLevel => before.PriceLevel != PlaceDetailsPolicy.Wire(after.PriceLevel),
            _ => false,
        });

    /// <summary>The fields a new place has a value for (its sources are recorded on add).</summary>
    public static IEnumerable<string> Present(SwoovrPlace p) => Changed(new GooglePlacePrefill(null, "", "", null, null, null, null, null, null, null, null, null, null, null,
        null, null, null, "unknown"), p);
}
