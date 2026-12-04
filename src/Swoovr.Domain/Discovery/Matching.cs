namespace Swoovr.Domain;

/// <summary>
/// A configurable profile option list (D138): genders and orientations are data with stable ids, labels and order.
/// Kind is "gender" or "orientation".
/// </summary>
public sealed class ProfileOption
{
    public string Kind { get; set; } = "";
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public int SortOrder { get; set; }
    public bool Available { get; set; } = true;
}

/// <summary>
/// The member's identity details (D138), each separate and optional except where Dating needs them: gender (with an
/// optional description for "another gender"), pronouns, orientation, what is shown publicly, and Dating's "show me".
/// Orientation never decides who someone sees. Hiding a detail never removes the member from reciprocal matching.
/// </summary>
public sealed class MemberIdentity
{
    public Guid AccountId { get; set; }
    public string? GenderId { get; set; }
    public string? GenderDescription { get; set; }
    /// <summary>
    /// Issue 389 (D382, Q181.6 A): a pronoun option id (D138 option data, kind "pronoun"); <see cref="MatchPolicy.SelfDescribe"/>
    /// keeps the member's own words in <see cref="Pronouns"/> (up to 50 characters).
    /// </summary>
    public string? PronounId { get; set; }
    /// <summary>The member's own pronouns, only with <see cref="PronounId"/> "self" (up to <see cref="MatchPolicy.PronounsMax"/>).</summary>
    public string? Pronouns { get; set; }
    public string? OrientationId { get; set; }
    public bool ShowGender { get; set; } = true;
    /// <summary>D382 (Q181.6 A): pronouns have their own switch, on by default (D175 showed them under "Show my gender").</summary>
    public bool ShowPronouns { get; set; } = true;
    public bool ShowOrientation { get; set; }
    /// <summary>D139: the calculated age shows by default and can be hidden; filters still use the private date of birth.</summary>
    public bool ShowAge { get; set; } = true;
    /// <summary>Dating "show me": one or more gender ids (D138).</summary>
    public List<string> DatingShowMe { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>
    /// Issue 568 (D436): when the gender, pronouns or age as others see them last changed (a hidden value changing never
    /// counts). Feeds "Profile updated"; only a time, never what changed.
    /// </summary>
    public DateTimeOffset? PresentationChangedAt { get; set; }
    /// <summary>Issue 568 (D436): when the orientation as shown in Dating last changed (D175: Dating only, under its switch).</summary>
    public DateTimeOffset? OrientationChangedAt { get; set; }
}

public enum ChipMatch { Any, All }
public enum VisitorVisibility { Both, Current, Upcoming, Neither }
public enum ExploreSort { Recent, Compatibility }

/// <summary>
/// One member's filters for one mode (D137, D347). Every tier: age range, required chips (any or all), excluded chips
/// (reciprocal, D140), ID Verified only, Photo Verified only (D486), visitor visibility and distance (Free up to 50 km; Plus and Premium up to
/// 500 km). Plus: compatibility sorting. Height, body
/// type, lifestyle, education and profession wait for their profile fields; saved searches come later.
/// </summary>
public sealed class ModeFilter
{
    public Guid AccountId { get; set; }
    public string ModeId { get; set; } = "";
    public int? MinAge { get; set; }
    public int? MaxAge { get; set; }
    public List<Guid> RequiredChips { get; set; } = [];
    public ChipMatch RequiredMatch { get; set; }
    public List<Guid> ExcludedChips { get; set; } = [];
    public bool IdVerifiedOnly { get; set; }
    /// <summary>D486 (DEFAULT, #718): only people whose Photo Verified badge is current (<see cref="MatchFacts.PhotoVerified"/>).</summary>
    public bool PhotoVerifiedOnly { get; set; }
    /// <summary>D526 (Q210.3 A, #59): only people whose "Available for…" status is active in this mode (<see cref="MatchFacts.Available"/>).
    /// Every tier. Viewer-only: never part of the reciprocal facts.</summary>
    public bool AvailableNow { get; set; }
    public VisitorVisibility Visitors { get; set; }
    /// <summary>Distance between home cities, within the market (D347: Free up to 50 km, paid up to 500 km).</summary>
    public int? MaxDistanceKm { get; set; }
    /// <summary>Plus: compatibility (shared chips first) instead of most recent.</summary>
    public ExploreSort Sort { get; set; }
    /// <summary>
    /// D472 (#682): Must have and Must not have on profile details, as JSON (<see cref="DetailFilterPolicy.Serialize"/>).
    /// Viewer-only: never part of the reciprocal facts. Evaluated against saved answers at query time, so no answer is ever
    /// copied here.
    /// </summary>
    public string DetailCriteria { get; set; } = "[]";
    /// <summary>D536 (DEFAULT, #834): leave out people whose request to this member, in this mode, this member declined
    /// (<see cref="DeclinedFilterPolicy"/>). Off by default; viewer-only and never part of the reciprocal facts.</summary>
    public bool HideDeclined { get; set; }
    /// <summary>Issue 830 (D544): the activity filter's wire value (<see cref="ActivityPolicy"/>); null is All. Viewer-only, every
    /// plan, and never part of the reciprocal facts or the order.</summary>
    public string? Activity { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public enum FilterError { None, AgeRange, UnknownChip, TooManyChips, ChipBothWays, PlusRequired, Distance, UnknownGender, ShowMeRequired, TextTooLong }

/// <summary>
/// What one person looks like to the matcher: facts from application records only. Age comes from the private date of
/// birth (never shown unless the person allows it); chips are this mode's chips.
/// </summary>
/// <param name="Bot">Official bots (Q11) take part only where an admin authorised them; they have no date of birth or gender, so the
/// Dating "show me" check doesn't apply to them (DEFAULT, D157). Excluded chips still do.</param>
/// <param name="PhotoVerified">D486 (DEFAULT, #718): Photo Verified stands now (PhotoVerificationPolicy.Current: verified
/// and before its 12-month end, D469).</param>
/// <param name="Available">D526 (Q210, #59): an active "Available for…" status that includes this mode (AvailabilityPolicy.ShowsIn).</param>
public sealed record MatchFacts(int? Age, IReadOnlySet<Guid> Chips, IReadOnlySet<Guid> Excluded, bool IdVerified, string? GenderId,
    IReadOnlyCollection<string> ShowMe, double? Latitude, double? Longitude, bool Bot = false, bool PhotoVerified = false, bool Available = false);

/// <summary>
/// Discovery matching (D137–D140): reciprocal rules that decide whether two people may find and contact each other in
/// a mode, and the viewer's own filters that narrow only their results. Market, safety and reciprocity rules always win
/// over filters; missing attributes don't exclude unless a filter requires them; a chip alone never excludes anyone.
/// </summary>
public static class MatchPolicy
{
    public const int MaxRequiredChips = 5, MaxExcludedChips = 10, MinAge = AgePolicy.Adult, MaxAge = AgePolicy.MaxAge, MaxDistanceKm = 500;
    public const int TextMax = 40;
    /// <summary>Issue 389 (owner): self-described pronouns are stored as varchar(50).</summary>
    public const int PronounsMax = 50;
    public const string SelfDescribe = "self", TransMan = "trans-man", TransWoman = "trans-woman", Man = "man", Woman = "woman";

    /// <summary>
    /// Whether two people may see and contact each other in a mode at all (both directions): no chip either one excluded
    /// is held by the other (D140), and in Dating each one's gender is in the other's "show me" (D138).
    /// </summary>
    public static bool Reciprocal(string modeId, MatchFacts a, MatchFacts b)
    {
        if (a.Excluded.Overlaps(b.Chips) || b.Excluded.Overlaps(a.Chips)) return false;
        if (modeId != ConnectionModeIds.Dating || a.Bot || b.Bot) return true;
        return a.GenderId is not null && b.GenderId is not null && Includes(a.ShowMe, b.GenderId) && Includes(b.ShowMe, a.GenderId);
    }

    /// <summary>"Prefer not to say" is a privacy choice, not a gender: never a "show me" value (D161).</summary>
    public const string PreferNotToSay = "unsaid";

    /// <summary>
    /// Owner answer to Q57 (D161): someone who prefers not to say stays discoverable to every "show me" (other filters
    /// still apply); "Another gender" is an inclusive "show me" category matching people who chose it. Neither option
    /// limits the person who chose it to others with the same option: their own "show me" decides what they see.
    /// </summary>
    public static bool Includes(IReadOnlyCollection<string> showMe, string gender) => gender == PreferNotToSay || showMe.Contains(ShowMeGroup(gender));

    /// <summary>
    /// Issue 389 (D382 DEFAULT, Q181.1 A): Trans man and Trans woman are genders a member can choose, and "show me" keeps
    /// Man, Woman, Non-binary and Another gender: "Man" includes Man and Trans man, "Woman" includes Woman and Trans woman.
    /// </summary>
    public static string ShowMeGroup(string gender) => gender switch { TransMan => Man, TransWoman => Woman, _ => gender };

    /// <summary>D382: whether a gender id can be a "show me" value (never "Prefer not to say", D161, and not the trans genders, 181.1 A).</summary>
    public static bool ShowMeOption(string gender) => gender is not (PreferNotToSay or TransMan or TransWoman);

    /// <summary>Whether a member has what Dating needs to take part (D138, D139): a gender and at least one "show me".</summary>
    public static bool DatingReady(MatchFacts facts) => facts.GenderId is not null && facts.ShowMe.Count > 0;

    /// <summary>
    /// The viewer's own filters (narrow only their results). D347: the distance filter counts for every tier, capped at
    /// the tier's maximum, so a lapsed paid member's saved 100–500 km filter applies as 50 km until they upgrade.
    /// </summary>
    /// <param name="distanceKnown">D352: false while either member's active location is a checked-in trip; their home cities
    /// say nothing about where they are, so the home-city distance filter doesn't apply (GPS filtering comes with Near me).</param>
    public static bool FilterAllows(ModeFilter? filter, MatchFacts viewer, MatchFacts person, PlanTier tier, bool distanceKnown = true)
    {
        if (filter is null) return true;
        if (filter.MinAge is { } min && (person.Age is null || person.Age < min)) return false;
        if (filter.MaxAge is { } max && (person.Age is null || person.Age > max)) return false;
        if (filter.RequiredChips.Count > 0)
        {
            var hits = filter.RequiredChips.Count(person.Chips.Contains);
            if (filter.RequiredMatch == ChipMatch.All ? hits < filter.RequiredChips.Count : hits == 0) return false;
        }
        if (filter.IdVerifiedOnly && !person.IdVerified) return false;
        // D486 (DEFAULT, #718): an expired or revoked Photo Verified badge doesn't count.
        if (filter.PhotoVerifiedOnly && !person.PhotoVerified) return false;
        // D526 (Q210.3 A): an expired status, or one set for other modes, doesn't count.
        if (filter.AvailableNow && !person.Available) return false;
        if (filter.MaxDistanceKm is { } km && distanceKnown)
        {
            // #90: compared against the band the filter falls in, never a finer distance; D347: capped at the tier's maximum.
            var limit = Math.Min(LocationPrivacy.Snap(km)!.Value, LocationPrivacy.MaxFor(tier));
            if (DistanceKm(viewer, person) is not { } d || d > limit) return false;
        }
        return true;
    }

    /// <summary>Shared chips, the beta's first compatibility indicator (D140): ranks, never excludes.</summary>
    public static int Shared(MatchFacts a, MatchFacts b) => a.Chips.Count(b.Chips.Contains);

    public static double? DistanceKm(MatchFacts a, MatchFacts b) =>
        a.Latitude is { } la && a.Longitude is { } lo && b.Latitude is { } lb && b.Longitude is { } lob ? PlaceNames.DistanceKm(la, lo, lb, lob) : null;

    /// <summary>
    /// Checks a filter update against the mode's chips and the member's tier (D137, D347: definitions and entitlements are
    /// server-side). A distance above the tier's maximum is refused, never lowered, unless it is the member's unchanged
    /// saved value (<paramref name="savedDistanceKm"/>), so a lapsed paid member can still save their other filters and
    /// gets the wider distance back on upgrade.
    /// </summary>
    public static FilterError Check(ModeFilter filter, IReadOnlySet<Guid> modeChips, PlanTier tier, int? savedDistanceKm = null)
    {
        if (filter.MinAge is < MinAge or > MaxAge || filter.MaxAge is < MinAge or > MaxAge || filter.MinAge > filter.MaxAge) return FilterError.AgeRange;
        if (filter.RequiredChips.Count > MaxRequiredChips || filter.ExcludedChips.Count > MaxExcludedChips) return FilterError.TooManyChips;
        if (filter.RequiredChips.Concat(filter.ExcludedChips).Any(c => !modeChips.Contains(c))) return FilterError.UnknownChip;
        if (filter.RequiredChips.Intersect(filter.ExcludedChips).Any()) return FilterError.ChipBothWays;
        if (filter.MaxDistanceKm is < 1 or > MaxDistanceKm) return FilterError.Distance;
        if (filter.MaxDistanceKm is { } km && LocationPrivacy.Snap(km) > LocationPrivacy.MaxFor(tier) && km != savedDistanceKm) return FilterError.PlusRequired;
        if (tier < PlanTier.Plus && filter.Sort != ExploreSort.Recent) return FilterError.PlusRequired;
        return FilterError.None;
    }

    /// <summary>Checks identity details against the option lists (D138).</summary>
    public static FilterError Check(MemberIdentity identity, IReadOnlySet<string> genders, IReadOnlySet<string> orientations, IReadOnlySet<string>? pronouns = null)
    {
        if (identity.GenderId is { } g && !genders.Contains(g)) return FilterError.UnknownGender;
        if (identity.OrientationId is { } o && !orientations.Contains(o)) return FilterError.UnknownGender;
        if (identity.DatingShowMe.Any(s => !genders.Contains(s) || !ShowMeOption(s))) return FilterError.UnknownGender;
        if (identity.PronounId is { } p && pronouns is not null && !pronouns.Contains(p)) return FilterError.UnknownGender;
        // D382: own words only with "Self-describe", and Self-describe needs them.
        if ((identity.PronounId == SelfDescribe) != (identity.Pronouns is not null)) return FilterError.UnknownGender;
        if (identity.GenderDescription is { Length: > TextMax } || identity.Pronouns is { Length: > PronounsMax }) return FilterError.TextTooLong;
        if (identity.Pronouns is { } words && words.Any(char.IsControl)) return FilterError.TextTooLong;
        return FilterError.None;
    }

    /// <summary>
    /// D382 (Q181.6 A): maps free-text pronouns from an older client (or a saved D175 value) to an option: the option whose
    /// label matches ignoring case and spaces, else Self-describe with the words kept.
    /// </summary>
    public static (string? Id, string? Words) Pronoun(string? text, IEnumerable<ProfileOption> options)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, null);
        var key = Key(text);
        var match = options.FirstOrDefault(o => o.Kind == "pronoun" && o.Id != SelfDescribe && Key(o.Label) == key);
        return match is null ? (SelfDescribe, text.Trim()) : (match.Id, null);
    }

    private static string Key(string value) => new(value.Where(c => !char.IsWhiteSpace(c)).Select(char.ToLowerInvariant).ToArray());

    /// <summary>
    /// Visitor visibility (D137) for the destination feed: whether a traveller whose stay has (current) or hasn't
    /// (upcoming) started shows to this viewer.
    /// </summary>
    public static bool ShowsVisitor(VisitorVisibility visibility, bool started) => visibility switch
    {
        VisitorVisibility.Both => true,
        VisitorVisibility.Current => started,
        VisitorVisibility.Upcoming => !started,
        _ => false,
    };
}
