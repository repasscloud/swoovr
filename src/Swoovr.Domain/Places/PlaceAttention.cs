namespace Swoovr.Domain;

// D529 (issue 824, epic 820): Admin › Places › Needs attention. Worked out from Swoovr's own saved data only: never a provider
// call, never provider content. D530 (issue 825): a linked place's last re-run check outcome (an internal status word) adds
// check-changed, check-moved, check-closed or check-not-found. Ownership joins with issue 826.

/// <summary>
/// What a place needs. Wire values: incomplete-address, no-map-point, no-hours, no-time-zone, possible-duplicate, and from the
/// last re-run check (D530) check-changed, check-moved, check-closed, check-not-found.
/// </summary>
public enum PlaceAttentionReason { IncompleteAddress, NoMapPoint, NoHours, NoTimeZone, PossibleDuplicate, CheckChanged, CheckMoved, CheckClosed, CheckNotFound }

/// <summary>The few fields the duplicate and attention rules read, so the list can work them out without loading whole rows.</summary>
public sealed record PlaceAttentionFacts(Guid Id, string NameKey, string? SuburbKey, string? Postcode, string CountryCode, double? Latitude, double? Longitude,
    bool HasHours, bool HasTimeZone, SwoovrPlaceStatus Status, PlaceCheckOutcome? LastCheck = null);

public static class PlaceAttention
{
    /// <summary>Two places with the same name this close (metres) are possible duplicates even when their suburbs differ.</summary>
    public const double NearbyMetres = 200;

    /// <summary>
    /// Countries and territories without a postcode system (a missing postcode there is not an incomplete address). DEFAULT,
    /// from the Universal Postal Union's list of countries without postcodes; staff can still enter one.
    /// </summary>
    public static readonly IReadOnlySet<string> NoPostcode = new HashSet<string>(StringComparer.Ordinal)
    {
        "AE", "AG", "AO", "AW", "BF", "BI", "BJ", "BO", "BS", "BW", "BZ", "CD", "CF", "CG", "CI", "CK", "CM", "CW", "DJ", "DM", "ER", "FJ", "GA", "GD",
        "GH", "GM", "GQ", "GY", "HK", "KI", "KM", "KN", "KP", "LC", "ML", "MO", "MR", "MW", "NR", "NU", "QA", "RW", "SB", "SC", "SL", "SR", "SS", "ST",
        "SX", "SY", "TD", "TF", "TG", "TK", "TL", "TO", "TV", "UG", "VU", "YE", "ZW",
    };

    public static string Wire(PlaceAttentionReason reason) => reason switch
    {
        PlaceAttentionReason.IncompleteAddress => "incomplete-address",
        PlaceAttentionReason.NoMapPoint => "no-map-point",
        PlaceAttentionReason.NoHours => "no-hours",
        PlaceAttentionReason.NoTimeZone => "no-time-zone",
        PlaceAttentionReason.CheckChanged => "check-changed",
        PlaceAttentionReason.CheckMoved => "check-moved",
        PlaceAttentionReason.CheckClosed => "check-closed",
        PlaceAttentionReason.CheckNotFound => "check-not-found",
        _ => "possible-duplicate",
    };

    /// <summary>Great-circle distance in metres (haversine; plenty for "the same corner").</summary>
    public static double Metres(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6_371_000;
        static double Rad(double d) => d * Math.PI / 180;
        var (dLat, dLon) = (Rad(lat2 - lat1), Rad(lon2 - lon1));
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>
    /// Possible duplicates (DEFAULT): the same name (PlaceNames.Key, so case and accents don't matter) and either the same suburb
    /// or map points within <see cref="NearbyMetres"/>. Different names at one address (a food court) are not duplicates.
    /// </summary>
    public static bool SamePlace(string nameKeyA, string? suburbKeyA, double? latA, double? lonA, string nameKeyB, string? suburbKeyB, double? latB, double? lonB)
    {
        if (nameKeyA.Length == 0 || !string.Equals(nameKeyA, nameKeyB, StringComparison.Ordinal)) return false;
        if (suburbKeyA is { Length: > 0 } && string.Equals(suburbKeyA, suburbKeyB, StringComparison.Ordinal)) return true;
        return latA is { } a1 && lonA is { } o1 && latB is { } a2 && lonB is { } o2 && Metres(a1, o1, a2, o2) <= NearbyMetres;
    }

    /// <summary>
    /// What each place needs, for every place that is listed or claimed (a retired place is out of members' search and has
    /// nothing to fix; it is found with the Retired status filter). Duplicates are only looked for among listed and claimed
    /// places. Places that need nothing are left out. DuplicateOf: the other places it may repeat.
    /// </summary>
    public static IReadOnlyDictionary<Guid, (IReadOnlyList<PlaceAttentionReason> Reasons, IReadOnlyList<Guid> DuplicateOf)> Find(IReadOnlyCollection<PlaceAttentionFacts> places)
    {
        var active = places.Where(p => p.Status != SwoovrPlaceStatus.Retired).ToList();
        var byName = active.GroupBy(p => p.NameKey, StringComparer.Ordinal).Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var result = new Dictionary<Guid, (IReadOnlyList<PlaceAttentionReason>, IReadOnlyList<Guid>)>();
        foreach (var p in active)
        {
            var reasons = new List<PlaceAttentionReason>();
            if (p.Postcode is null && !NoPostcode.Contains(p.CountryCode)) reasons.Add(PlaceAttentionReason.IncompleteAddress);
            if (p.Latitude is null || p.Longitude is null) reasons.Add(PlaceAttentionReason.NoMapPoint);
            if (!p.HasHours) reasons.Add(PlaceAttentionReason.NoHours);
            if (!p.HasTimeZone) reasons.Add(PlaceAttentionReason.NoTimeZone);
            var twins = byName.TryGetValue(p.NameKey, out var same)
                ? same.Where(o => o.Id != p.Id && SamePlace(p.NameKey, p.SuburbKey, p.Latitude, p.Longitude, o.NameKey, o.SuburbKey, o.Latitude, o.Longitude)).Select(o => o.Id).Order().ToList()
                : [];
            if (twins.Count > 0) reasons.Add(PlaceAttentionReason.PossibleDuplicate);
            switch (p.LastCheck)
            {
                case PlaceCheckOutcome.Changed: reasons.Add(PlaceAttentionReason.CheckChanged); break;
                case PlaceCheckOutcome.Moved: reasons.Add(PlaceAttentionReason.CheckMoved); break;
                case PlaceCheckOutcome.Closed: reasons.Add(PlaceAttentionReason.CheckClosed); break;
                case PlaceCheckOutcome.NotFound: reasons.Add(PlaceAttentionReason.CheckNotFound); break;
            }
            if (reasons.Count > 0) result[p.Id] = (reasons, twins);
        }
        return result;
    }
}
