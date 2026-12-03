using System.Globalization;
using Swoovr.Admin.Components.Places;
using Swoovr.Client;
using Swoovr.Contracts;

namespace Swoovr.Admin;

/// <summary>
/// D529 (issue 824): Admin › Places wording and form handling shared by the list (its tabs and Add a place) and each place's
/// page: reading the posted form into a request, the Needs attention labels, and filling the form from a Google Maps preview
/// without overwriting what staff typed.
/// </summary>
public static class PlaceAdminText
{
    public const int PageSize = 25;

    /// <summary>
    /// D529 (PR 872 review): Retrieve details uses its own API client that waits 30 seconds, longer than the API's overall
    /// preview deadline (20 seconds by default, 25 at most), so the API's typed "timeout" answer arrives before this gives up.
    /// </summary>
    public const string PreviewClient = "admin-place-preview";
    public static readonly TimeSpan PreviewTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Runs a preview call. A timeout or transport failure (the API unreachable, or slower than PreviewTimeout) becomes a
    /// typed "timeout" outcome, never an unhandled form error, so the page keeps everything typed.
    /// </summary>
    public static async Task<(ApiResult<GooglePlacePreview>? Result, GooglePlacePreview? Failed)> PreviewAsync(Func<CancellationToken, Task<ApiResult<GooglePlacePreview>>> call,
        CancellationToken aborted, TimeProvider? clock = null)
    {
        try { return (await call(aborted), null); }
        catch (Exception error) when (error is HttpRequestException or IOException || (error is OperationCanceledException && !aborted.IsCancellationRequested))
        {
            return (null, new GooglePlacePreview("timeout", "Google Maps didn't answer in time. Try again in a moment, or add the place by hand.", null, [], [],
                (clock ?? TimeProvider.System).GetUtcNow()));
        }
    }

    /// <summary>
    /// D530 (issue 825): runs a place check, apply, link review or link on the preview client. A timeout or transport failure
    /// is a typed "timeout" (null result), never an unhandled form error.
    /// </summary>
    public static async Task<ApiResult<T>?> ProviderCallAsync<T>(Func<CancellationToken, Task<ApiResult<T>>> call, CancellationToken aborted)
    {
        try { return await call(aborted); }
        catch (Exception error) when (error is HttpRequestException or IOException || (error is OperationCanceledException && !aborted.IsCancellationRequested)) { return null; }
    }

    public const string ProviderTimeout = "Google Maps didn't answer in time. Try again in a moment; nothing was changed.";

    public static readonly (string Value, string Label)[] Statuses = [("", "Any status"), ("listed", "Listed"), ("claimed", "Claimed by a business"), ("retired", "Retired")];
    public static readonly (string Value, string Label)[] Tabs = [("all", "All places"), ("add", "Add a place"), ("attention", "Needs attention")];

    /// <summary>D531 (PR 882 review): the organisations list returns at most this many; more need a search by name.</summary>
    public const int OrganisationLimit = 200;

    /// <summary>D531 (issue 826): the Ownership filter on All places.</summary>
    public static readonly (string Value, string Label)[] Ownerships = [("", "Any owner"), ("claimed", "Claimed"), ("unclaimed", "Unclaimed"), ("pending", "Claim waiting")];

    /// <summary>D531: a claim's status and why an approved one ended.</summary>
    public static string ClaimLabel(string status, string? endReason = null) => status switch
    {
        "pending" => "Waiting for review",
        "approved" => "Owner",
        "rejected" => "Rejected",
        _ => endReason == "transferred" ? "Ended (transferred)" : "Ended (revoked)",
    };

    public static string ClaimTone(string status) => status switch { "approved" => "approve", "pending" => "pending", _ => "quiet" };

    /// <summary>D531: a timestamp for ownership (UTC, as the rest of Admin › Places).</summary>
    public static string When(DateTimeOffset at) => at.ToUniversalTime().ToString("d MMM yyyy, HH:mm 'UTC'", CultureInfo.InvariantCulture);

    /// <summary>D531: what a refused ownership change means, in the page's words (409s have their own codes).</summary>
    public static string? OwnershipRefusal(int status, string? code) => (status, code) switch
    {
        (409, "owner-changed") => "Someone changed this place's owner meanwhile. The page shows it now; check before trying again.",
        (409, "organisation-exists") => "An organisation with that name is already in Swoovr. Choose it from the list instead.",
        (409, "already-owner") => "That organisation already owns this place.",
        _ => null,
    };

    public static string StatusLabel(string status) => status switch { "listed" => "Listed", "claimed" => "Claimed by a business", _ => "Retired" };
    public static string StatusTone(string status) => status == "retired" ? "quiet" : "approve";

    public static string Attention(string reason) => reason switch
    {
        "incomplete-address" => "No postcode",
        "no-map-point" => "No map point",
        "no-hours" => "No opening hours",
        "no-time-zone" => "No time zone",
        "possible-duplicate" => "Possible duplicate",
        "check-changed" => "Google Maps has different details",
        "check-moved" => "Google Maps places it elsewhere",
        "check-closed" => "Google Maps says it has closed",
        "check-not-found" => "Google Maps no longer finds it",
        _ => reason,
    };

    // ---- D530 (issue 825): provider linkage, re-run check and per-field sources ----

    /// <summary>The canonical fields a check compares and a source is kept for, with their labels (PlaceProvenance.Fields).</summary>
    public static readonly (string Key, string Label)[] CanonicalFields =
        [("name", "Name"), ("kind", "Kind"), ("address", "Address"), ("map-point", "Map point"), ("phone", "Phone"), ("website", "Website"), ("hours", "Opening hours"), ("price-level", "Price level")];

    public static string FieldLabel(string key) => key == "place-id" ? "Google Place ID" : CanonicalFields.FirstOrDefault(f => f.Key == key).Label ?? key;

    public static string? SourceLabel(string? source) => source switch
    {
        "manual" => "Entered by staff",
        "partner" => "Supplied by the business",
        "provider-prefill-approved" => "Kept from Google Maps",
        _ => null,
    };

    public static string CheckOutcome(string? outcome) => outcome switch
    {
        "found" => "Linked",
        "unchanged" => "No differences",
        "changed" => "Different details",
        "closed" => "Closed on Google Maps",
        "moved" => "Placed elsewhere",
        "not-found" => "Not found",
        "quota" => "Usage limit reached",
        "error" => "Google Maps didn't answer",
        _ => "Not checked yet",
    };

    public static string CheckTone(string? outcome) => outcome switch { "found" or "unchanged" => "approve", null => "quiet", "closed" or "not-found" => "warn", _ => "pending" };

    public static string CheckNote(string? note) => note switch
    {
        "same" => "Same",
        "no-value" => "Google Maps gives none; Swoovr's is kept",
        "partner" => "The business's value is kept",
        _ => "",
    };

    /// <summary>A canonical field of a place or a provider suggestion as one line, for the side-by-side comparison.</summary>
    public static string FieldText(GooglePlacePrefill? v, string key, System.Globalization.CultureInfo culture)
    {
        if (v is null) return "—";
        string? text = key switch
        {
            "name" => v.Name,
            "kind" => PlaceDetailsText.KindLabel(v.Kind),
            // PR 879 review: every part PlaceRechecks.AddressParts compares, the full region name included (once when it is the
            // same as the state), so staff see what a check would change.
            "address" => string.Join(", ", new[] { v.AddressLine1, v.AddressLine2, v.DependentLocality, string.Join(' ', new[] { v.Suburb, v.State, v.Postcode }.Where(x => !string.IsNullOrWhiteSpace(x))),
                    string.Equals(v.RegionName?.Trim(), v.State?.Trim(), StringComparison.OrdinalIgnoreCase) ? null : v.RegionName, v.Country }
                .Where(x => !string.IsNullOrWhiteSpace(x))),
            "map-point" => v.Latitude is { } la && v.Longitude is { } lo ? $"{PlaceFields.Number(la)}, {PlaceFields.Number(lo)}" : null,
            "phone" => PlaceDetailsText.Phone(v.Phone, v.PhoneParts),
            "website" => v.Website,
            "hours" => PlaceDetailsText.WeekLines(v.Hours, culture) is { } lines ? string.Join(" · ", lines.Select(l => $"{l.Name[..3]} {l.Hours}")) : null,
            "price-level" => v.PriceLevel == "unknown" ? null : PlaceDetailsText.PriceLevels.FirstOrDefault(l => l.Value == v.PriceLevel).Label,
            _ => null,
        };
        return string.IsNullOrWhiteSpace(text) ? "Not set" : text;
    }

    /// <summary>The form keys behind each canonical field.</summary>
    private static string[] FormKeys(string field) => field switch
    {
        "address" => ["line1", "line2", "suburb", "state", "postcode", "country", "dependent", "region-name"],
        "map-point" => ["latitude", "longitude"],
        _ => [field],
    };

    /// <summary>
    /// The canonical fields of a prefilled form that still hold the preview's suggestion (every part as suggested, and at least
    /// one suggested): saved as provider-prefill-approved. Anything staff changed or added is saved as manual.
    /// </summary>
    public static List<string> KeptFromPreview(IReadOnlyDictionary<string, string> draft, GooglePlacePrefill prefill) =>
        CanonicalFields.Select(f => f.Key).Where(field =>
        {
            var keys = FormKeys(field);
            return keys.Any(k => Suggested(prefill, k) is not null)
                && keys.All(k => Suggested(prefill, k) is { } suggestion ? Current(draft, k) is { } now && Same(k, now, suggestion) : Current(draft, k) is null);
        }).ToList();

    /// <summary>A list URL that is safe to come back to from a place's page (a local /places address only).</summary>
    public static string Back(string? back) =>
        back is { Length: > 0 and <= 400 } b && (b == "/places" || b.StartsWith("/places?", StringComparison.Ordinal)) && !b.Contains("//", StringComparison.Ordinal) && !b.Contains('\\') ? b : "/places";

    /// <summary>
    /// Reads a posted place form (PlaceFields) into a request. A map point that isn't a number (PR 739 review) and hours the
    /// editor can't read (D528) are refused with the reason, never dropped.
    /// </summary>
    public static (SwoovrPlaceRequest? Request, string? Problem) Read(Func<string, string?> f, string? source, string? googlePlaceId = null, IReadOnlyList<string>? providerFields = null,
        string? phoneExtension = null)
    {
        var bad = false;
        double? D(string key)
        {
            if (string.IsNullOrWhiteSpace(f(key))) return null;
            if (double.TryParse(f(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)) return v;
            bad = true;
            return null;
        }
        var (latitude, longitude) = (D("latitude"), D("longitude"));
        if (bad) return (null, "Give the latitude and longitude as decimal numbers with a dot, for example -34.9285 and 138.6007, or leave both blank.");
        var (hours, hoursProblem) = PlaceDetailsText.ReadEditor(f);
        if (hoursProblem is not null) return (null, hoursProblem);
        return (new SwoovrPlaceRequest(f("name"), f("kind"), f("line1"), f("line2"), f("suburb"), f("state"), f("postcode"), f("country"), latitude, longitude, f("phone"), f("website"),
            hours, f("time-zone") ?? "", f("price-level") ?? "unknown", f("dependent") ?? "", f("region-name") ?? "",
            source == SwoovrPlaceSources.GoogleMapsPrefill ? SwoovrPlaceSources.GoogleMapsPrefill : SwoovrPlaceSources.Manual,
            source == SwoovrPlaceSources.GoogleMapsPrefill ? googlePlaceId : null, source == SwoovrPlaceSources.GoogleMapsPrefill ? providerFields : null,
            // PR 879 review: the preview's extension, only when the suggested phone was kept as it was.
            source == SwoovrPlaceSources.GoogleMapsPrefill && providerFields?.Contains("phone") == true ? phoneExtension : null), null);
    }

    // ---- Google Maps previews (D523, D529) ----

    public static string MissingField(string field) => field switch
    {
        "displayName" => "Name",
        "primaryType" or "types" => "Kind of place",
        "formattedAddress" or "addressComponents" or "postalAddress" => "Parts of the address",
        "location" => "Map point",
        "internationalPhoneNumber" or "nationalPhoneNumber" => "Phone",
        "websiteUri" => "Website",
        "regularOpeningHours" => "Opening hours",
        "businessStatus" => "Whether it's open",
        "priceLevel" => "Price level",
        "googleMapsUri" => "Google Maps link",
        "utcOffsetMinutes" => "Time offset",
        _ => field,
    };

    public static string Warning(string warning) => warning switch
    {
        "closed-permanently" => "Google Maps says this place has closed permanently.",
        "closed-temporarily" => "Google Maps says this place is closed for now.",
        "no-opening-hours" => "Google Maps has no opening hours for it.",
        "website-not-https" => "Its website isn't https, so it isn't filled in.",
        _ => warning,
    };

    public static string KindSource(string source) => source switch
    {
        "primary-type" => "from its main Google Maps type",
        "secondary-type" => "from another of its Google Maps types",
        _ => "no Google Maps type matched; Venue is the fallback",
    };

    /// <summary>The form fields a preview can fill, in form order, with their labels.</summary>
    public static readonly (string Key, string Label)[] PrefillFields =
    [
        ("name", "Name"), ("kind", "Kind"), ("country", "Country"), ("line1", "Street address"), ("line2", "Address line 2"), ("suburb", "Suburb or town"),
        ("state", "State"), ("postcode", "Postcode"), ("latitude", "Latitude"), ("longitude", "Longitude"), ("phone", "Phone"), ("website", "Website"),
        ("dependent", "Locality within the town"), ("region-name", "State or region, full name"), ("price-level", "Price level"), (HoursKey, "Opening hours"),
    ];

    public const string HoursKey = "hours";

    /// <summary>A preview's suggestion for one field ("hours" stands for the whole weekly editor), as the form would hold it.</summary>
    public static string? Suggested(GooglePlacePrefill p, string key) => key switch
    {
        "name" => p.Name,
        "kind" => p.Kind,
        "country" => p.Country,
        "line1" => p.AddressLine1,
        "line2" => p.AddressLine2,
        "suburb" => p.Suburb,
        "state" => p.State,
        "postcode" => p.Postcode,
        "latitude" => PlaceFields.Number(p.Latitude),
        "longitude" => PlaceFields.Number(p.Longitude),
        "phone" => p.Phone,
        "website" => p.Website,
        "dependent" => p.DependentLocality,
        "region-name" => p.RegionName,
        "price-level" => p.PriceLevel == "unknown" ? null : p.PriceLevel,
        HoursKey => p.Hours is { Days.Count: > 0 } h ? HoursText(day => Day(h, day)) : null,
        _ => null,
    };

    /// <summary>What the posted form holds for one field; null when it is empty (an unknown price level and unknown hours are empty).</summary>
    public static string? Current(IReadOnlyDictionary<string, string> draft, string key)
    {
        if (key == HoursKey)
        {
            if (PlaceDetailsText.EditorWeek.All(d => string.IsNullOrWhiteSpace(draft.GetValueOrDefault($"hours-{PlaceDetailsText.Wire(d)}-state")))) return null;
            return HoursText(day => (draft.GetValueOrDefault($"hours-{day}-state")?.Trim() ?? "", draft.GetValueOrDefault($"hours-{day}-times")?.Trim() ?? ""));
        }
        var value = draft.GetValueOrDefault(key)?.Trim();
        return string.IsNullOrEmpty(value) || (key == "price-level" && value == "unknown") ? null : value;
    }

    public static bool Same(string key, string? a, string? b) => key switch
    {
        "latitude" or "longitude" => double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
            ? Math.Abs(x - y) < 0.000001 : a == b,
        "country" or "website" => string.Equals(a, b, StringComparison.OrdinalIgnoreCase),
        _ => string.Equals(a?.Trim(), b?.Trim(), StringComparison.Ordinal),
    };

    /// <summary>
    /// Fills empty fields from the preview and lists the fields staff already filled differently (asked before overwriting).
    /// With <paramref name="use"/> ("*" for all, or one field key) those fields take the preview's value too.
    /// </summary>
    public static (List<string> Filled, List<(string Key, string Label, string Yours, string Google)> Conflicts) Apply(Dictionary<string, string> draft, GooglePlacePrefill p, string? use = null)
    {
        var filled = new List<string>();
        var conflicts = new List<(string, string, string, string)>();
        foreach (var (key, label) in PrefillFields)
        {
            if (Suggested(p, key) is not { } suggestion) continue;
            var current = Current(draft, key);
            if (current is not null && Same(key, current, suggestion)) continue;
            if (current is null || use == "*" || use == key)
            {
                Set(draft, p, key, suggestion);
                filled.Add(key);
            }
            else conflicts.Add((key, label, Display(key, current), Display(key, suggestion)));
        }
        return (filled, conflicts);
    }

    private static void Set(Dictionary<string, string> draft, GooglePlacePrefill p, string key, string value)
    {
        if (key != HoursKey) { draft[key] = value; return; }
        foreach (var day in PlaceDetailsText.EditorWeek)
        {
            var (state, times) = Day(p.Hours!, PlaceDetailsText.Wire(day));
            draft[$"hours-{PlaceDetailsText.Wire(day)}-state"] = state;
            draft[$"hours-{PlaceDetailsText.Wire(day)}-times"] = times;
        }
    }

    private static (string State, string Times) Day(SwoovrPlaceHours hours, string day) =>
        hours.Days.FirstOrDefault(d => d.Day == day) is { } d ? (d.State, d.State == "open" ? PlaceDetailsText.FormatIntervals(d.Intervals) : "") : ("", "");

    /// <summary>The week as one comparable line: "Mon open 12:00-00:00 · Tue closed · …".</summary>
    private static string HoursText(Func<string, (string State, string Times)> day) =>
        string.Join(" · ", PlaceDetailsText.EditorWeek.Select(d => (Name: d.ToString()[..3], Hours: day(PlaceDetailsText.Wire(d))))
            .Select(x => $"{x.Name} {(x.Hours.State switch { "" => "not known", "open" => x.Hours.Times, "open-24h" => "24 hours", var s => s })}"));

    private static string Display(string key, string value) => key switch
    {
        "kind" => PlaceDetailsText.KindLabel(value),
        "price-level" => PlaceDetailsText.PriceLevels.FirstOrDefault(l => l.Value == value).Label ?? value,
        _ => value,
    };
}
