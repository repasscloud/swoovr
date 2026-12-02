namespace Swoovr.Domain;

// D530 (issue 825, epic 820): a place's provider linkage, its last re-run check and where each canonical field came from.
// Only small internal metadata is kept: the Google Place ID (stored under Google's Place ID exemption), when the place was
// last checked and the outcome, and one source word per field. Never a provider value, raw payload, provider types,
// ratings, URLs, hours or historical differences.

/// <summary>
/// The outcome of the last check with the provider. Wire values: found (linked; nothing compared yet), unchanged, changed,
/// closed, moved, not-found, quota, error.
/// </summary>
public enum PlaceCheckOutcome { Found, Unchanged, Changed, Closed, Moved, NotFound, Quota, Error }

/// <summary>Where a canonical field's saved value came from. Wire: manual, partner, provider-prefill-approved.</summary>
public enum PlaceFieldSource { Manual, Partner, ProviderPrefillApproved }

public static class PlaceProvenance
{
    // The canonical fields a source is kept for, and that a re-run check compares. An address is one field (its parts only
    // make sense together), as is a map point (latitude and longitude). The time zone is never suggested by a provider.
    public const string Name = "name", Kind = "kind", Address = "address", MapPoint = "map-point", Phone = "phone", Website = "website", Hours = "hours", PriceLevel = "price-level";
    public static readonly IReadOnlyList<string> Fields = [Name, Kind, Address, MapPoint, Phone, Website, Hours, PriceLevel];
    /// <summary>A pseudo-field a check offers when the provider now gives the place a different Place ID.</summary>
    public const string PlaceId = "place-id";
    public const int PlaceIdMax = 512;

    public static string Wire(PlaceFieldSource source) => source switch
    {
        PlaceFieldSource.Partner => "partner",
        PlaceFieldSource.ProviderPrefillApproved => "provider-prefill-approved",
        _ => "manual",
    };

    public static PlaceFieldSource? Source(string? wire) => wire switch
    {
        "manual" => PlaceFieldSource.Manual,
        "partner" => PlaceFieldSource.Partner,
        "provider-prefill-approved" => PlaceFieldSource.ProviderPrefillApproved,
        _ => null,
    };

    public static string Wire(PlaceCheckOutcome outcome) => outcome switch
    {
        PlaceCheckOutcome.Found => "found",
        PlaceCheckOutcome.Unchanged => "unchanged",
        PlaceCheckOutcome.Changed => "changed",
        PlaceCheckOutcome.Closed => "closed",
        PlaceCheckOutcome.Moved => "moved",
        PlaceCheckOutcome.NotFound => "not-found",
        PlaceCheckOutcome.Quota => "quota",
        _ => "error",
    };

    /// <summary>A Google Place ID as Swoovr accepts it: the id part of a places/&lt;id&gt; resource (letters, digits, _ and -).</summary>
    public static bool ValidPlaceId(string? id) => id is { Length: > 0 and <= PlaceIdMax } && GoogleMapsLinks.IsPlaceResource("places/" + id);

    /// <summary>
    /// The source of each field after a staff save: a field whose value changed becomes manual (or provider-prefill-approved
    /// when staff kept a provider suggestion for it); an unchanged field keeps its source. Null when nothing is known.
    /// </summary>
    public static Dictionary<string, PlaceFieldSource>? AfterSave(IReadOnlyDictionary<string, PlaceFieldSource>? before, IEnumerable<string> changed,
        IReadOnlySet<string> fromProvider)
    {
        var sources = before is null ? new Dictionary<string, PlaceFieldSource>() : new Dictionary<string, PlaceFieldSource>(before);
        foreach (var field in changed.Where(Fields.Contains))
            sources[field] = fromProvider.Contains(field) ? PlaceFieldSource.ProviderPrefillApproved : PlaceFieldSource.Manual;
        return sources.Count == 0 ? null : sources;
    }
}
