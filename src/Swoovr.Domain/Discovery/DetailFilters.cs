using System.Text.Json;

namespace Swoovr.Domain;

/// <summary>
/// D472 (#682): one detail filter in a mode. Mode is <see cref="DetailFilterPolicy.Must"/> ("must have": the person's saved
/// answer includes at least one of Options) or <see cref="DetailFilterPolicy.MustNot"/> ("must not have": it includes none
/// of them). Options are catalogue option ids; a yes/no detail uses "yes" and "no".
/// </summary>
public sealed record DetailCriterion(string Detail, string Mode, IReadOnlyList<string> Options);

public enum DetailFilterError { None, TooMany, Ineligible, InvalidOptions, Duplicate, Overlap }

/// <summary>
/// D472 (owner, 29 November 2026, CONFIRMED): Must have and Must not have on profile details, viewer-only. The filter reads
/// the other member's saved answer whether or not they published it (profile visibility and filter eligibility are separate
/// concerns), and only for details the catalogue marks <see cref="AttributeDefinition.Filterable"/> in that mode: never free
/// text, measures, sensitive, restricted (D473) or intimate details, never relationship style (D482). Nothing here ranks,
/// boosts or suppresses: a person is kept or left out, and the order of the rest is unchanged. Nothing says why someone was
/// kept, and nothing counts who was left out.
/// DEFAULTs: an unanswered detail (no row) never excludes anyone, even under Must have; "Prefer not to say" counts as no
/// answer for filtering (it never satisfies Must have and is never excluded by Must not have); options within one criterion
/// are "any of", and criteria AND together; at most <see cref="MaxCriteria"/> criteria per mode (combination inference).
/// </summary>
public static class DetailFilterPolicy
{
    public const string Must = "must", MustNot = "mustNot";
    /// <summary>DEFAULT (D472 combination-inference mitigation): at most this many detail criteria per mode.</summary>
    public const int MaxCriteria = 5;
    public const string Yes = "yes", No = "no", PreferNot = "prefer-not";

    /// <summary>Whether a detail may be filtered on in this mode: Filterable and allowed in the mode.</summary>
    public static bool Eligible(AttributeDefinition? definition, string modeId) => definition is { Filterable: true } && definition.Modes.Contains(modeId);

    /// <summary>The details a member can filter on in this mode, in catalogue order.</summary>
    public static IReadOnlyList<AttributeDefinition> EligibleDetails(string modeId) => ProfileAttributes.All.Where(d => Eligible(d, modeId)).ToList();

    /// <summary>
    /// The option ids a filter may choose for a detail: its current options without "Prefer not to say" (never filterable)
    /// or retired ones; "yes" and "no" for a yes/no detail.
    /// </summary>
    public static IReadOnlyList<string> Options(AttributeDefinition definition) => definition.Kind == AttributeKind.Boolean
        ? [Yes, No]
        : definition.Options.Where(o => !o.Deprecated && o.Id != PreferNot).Select(o => o.Id).ToList();

    /// <summary>
    /// Checks criteria submitted for a mode and returns them clean (options distinct and in catalogue order, criteria in
    /// catalogue order, Must before Must not). Every criterion must name an eligible detail and valid options; refused otherwise.
    /// </summary>
    public static DetailFilterError Check(IReadOnlyList<DetailCriterion> criteria, string modeId, out List<DetailCriterion> clean)
    {
        clean = [];
        if (criteria.Count > MaxCriteria) return DetailFilterError.TooMany;
        foreach (var c in criteria)
        {
            var definition = ProfileAttributes.Find(c.Detail);
            if (!Eligible(definition, modeId) || c.Mode is not (Must or MustNot)) return DetailFilterError.Ineligible;
            var allowed = Options(definition!);
            if (c.Options is null || c.Options.Count == 0 || c.Options.Count > allowed.Count || c.Options.Distinct().Count() != c.Options.Count
                || c.Options.Any(o => !allowed.Contains(o)))
                return DetailFilterError.InvalidOptions;
            if (clean.Any(x => x.Detail == c.Detail && x.Mode == c.Mode)) return DetailFilterError.Duplicate;
            // A detail can have both, but never the same option in both.
            if (clean.FirstOrDefault(x => x.Detail == c.Detail) is { } other && other.Options.Intersect(c.Options).Any()) return DetailFilterError.Overlap;
            clean.Add(new DetailCriterion(c.Detail, c.Mode, allowed.Where(c.Options.Contains).ToList()));
        }
        clean = Ordered(clean);
        return DetailFilterError.None;
    }

    /// <summary>
    /// Saved criteria as they apply now: a criterion whose detail is no longer eligible in this mode is ignored, and options
    /// no longer offered are dropped (a criterion left with none is ignored). The next save stores only these.
    /// </summary>
    public static List<DetailCriterion> Usable(IEnumerable<DetailCriterion> saved, string modeId)
    {
        var usable = new List<DetailCriterion>();
        foreach (var c in saved)
        {
            var definition = ProfileAttributes.Find(c.Detail);
            if (!Eligible(definition, modeId) || c.Mode is not (Must or MustNot) || usable.Any(x => x.Detail == c.Detail && x.Mode == c.Mode)) continue;
            var options = Options(definition!).Where(o => c.Options?.Contains(o) == true).ToList();
            if (options.Count > 0) usable.Add(new DetailCriterion(c.Detail, c.Mode, options));
        }
        return Ordered(usable).Take(MaxCriteria).ToList();
    }

    private static List<DetailCriterion> Ordered(List<DetailCriterion> criteria)
    {
        var order = ProfileAttributes.All.Select((d, i) => (d.Id, i)).ToDictionary(x => x.Id, x => x.i);
        return criteria.OrderBy(c => order.GetValueOrDefault(c.Detail, int.MaxValue)).ThenBy(c => c.Mode == Must ? 0 : 1).ToList();
    }

    /// <summary>
    /// The option ids a saved answer holds for filtering: "yes"/"no" for a yes/no detail, the option ids otherwise, without
    /// "Prefer not to say". Empty means "no answer" for filtering. A sealed (restricted) value is never read here: its plain
    /// value is the JSON null.
    /// </summary>
    public static IReadOnlySet<string> AnswerOptions(AttributeDefinition definition, string json)
    {
        if (definition.Kind == AttributeKind.Boolean) return json.Trim() switch { "true" => new HashSet<string> { Yes }, "false" => new HashSet<string> { No }, _ => new HashSet<string>() };
        return ProfileAttributes.OptionIds(json).Where(o => o != PreferNot).ToHashSet();
    }

    /// <summary>
    /// Whether a person passes the viewer's detail criteria, given that person's saved answers (detail id to stored JSON,
    /// published or not). Criteria for details that aren't eligible are skipped (catalogue changes), an unanswered detail
    /// never excludes, Must have needs any one of its options, Must not have excludes on any one, and all criteria must pass.
    /// </summary>
    public static bool Allows(IReadOnlyList<DetailCriterion> criteria, IReadOnlyDictionary<string, string> answers, string modeId)
    {
        foreach (var c in criteria)
        {
            var definition = ProfileAttributes.Find(c.Detail);
            if (!Eligible(definition, modeId) || !answers.TryGetValue(c.Detail, out var json)) continue;
            var held = AnswerOptions(definition!, json);
            if (held.Count == 0) continue;
            var hit = c.Options.Any(held.Contains);
            if (c.Mode == Must && !hit || c.Mode == MustNot && hit) return false;
        }
        return true;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The stored form (mode_filters.detail_criteria, jsonb): [{"detail","mode","options":[...]}].</summary>
    public static string Serialize(IReadOnlyList<DetailCriterion> criteria) => JsonSerializer.Serialize(criteria, Json);

    /// <summary>The stored criteria; anything unreadable is treated as none.</summary>
    public static List<DetailCriterion> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return (JsonSerializer.Deserialize<List<DetailCriterion>>(json, Json) ?? []).Where(c => c?.Detail is not null && c.Mode is not null && c.Options is not null).ToList(); }
        catch (JsonException) { return []; }
    }
}
