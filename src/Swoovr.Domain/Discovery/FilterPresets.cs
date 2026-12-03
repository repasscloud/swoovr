using System.Globalization;

namespace Swoovr.Domain;

/// <summary>
/// D538 (DEFAULT, #837): a member's private, named Explore filter preset for one mode. The filter values are a versioned
/// JSON snapshot (<see cref="Snapshot"/>) of the member-settable filter fields, so fields added to the filter later are
/// carried without a schema change. A preset is only ever read by the member who saved it: it is never shared, never
/// shown to anyone else and never read by Explore or ranking. Applying one fills the filter form; the member saves it
/// through the ordinary filter save (D137, D347), so every filter rule and entitlement still applies.
/// </summary>
public sealed class FilterPreset
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public string ModeId { get; set; } = "";
    /// <summary>The member's own name for it (<see cref="FilterPresetPolicy.Name"/>), unique per mode ignoring case.</summary>
    public string Name { get; set; } = "";
    /// <summary><see cref="FilterPresetPolicy.Key"/> of <see cref="Name"/>: what the unique index compares.</summary>
    public string NameKey { get; set; } = "";
    /// <summary>1 to <see cref="FilterPresetPolicy.MaxPerMode"/>, unique per account and mode: the database holds the limit.</summary>
    public int Slot { get; set; }
    /// <summary>The filter values as JSON (an object; member-settable filter fields by their wire names).</summary>
    public string Snapshot { get; set; } = "{}";
    /// <summary>The snapshot's format (<see cref="FilterPresetPolicy.SchemaVersion"/> when saved).</summary>
    public int SchemaVersion { get; set; }
    /// <summary>Starts at 1 and goes up with each rename; a rename naming an older revision is refused.</summary>
    public int Revision { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public enum PresetNameError { None, Empty, TooLong, Invalid }

/// <summary>D538 (DEFAULT, #837): the rules for presets that don't depend on the filter's fields.</summary>
public static class FilterPresetPolicy
{
    /// <summary>DEFAULT: up to 5 presets per mode; a name of up to 40 characters.</summary>
    public const int MaxPerMode = 5, NameMax = 40;
    /// <summary>The snapshot format written today. A newer one (from a later release) is still read, field by field.</summary>
    public const int SchemaVersion = 1;

    /// <summary>
    /// A preset name: trimmed, inner spaces collapsed to one, 1 to <see cref="NameMax"/> characters, no control or
    /// invisible formatting characters.
    /// </summary>
    public static PresetNameError Name(string? raw, out string name)
    {
        name = string.Join(' ', (raw ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (name.Length == 0) return PresetNameError.Empty;
        if (name.Any(c => char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)) return PresetNameError.Invalid;
        if (name.Length > NameMax) return PresetNameError.TooLong;
        return PresetNameError.None;
    }

    /// <summary>Names compare ignoring case: "Weekend" and "weekend" are the same preset name in a mode.</summary>
    public static string Key(string name) => name.ToLowerInvariant();

    /// <summary>
    /// D137 (CONFIRMED): saved searches are a paid feature; Q223 223.1 A (owner, 3 December 2026): both paid plans, Plus
    /// and Premium, may save a preset. Presets already saved stay the member's after the paid plan lapses: listed, applied
    /// under today's plan, renamed, deleted, exported.
    /// </summary>
    public static bool CanSave(PlanTier tier) => tier is PlanTier.Plus or PlanTier.Premium;

    /// <summary>The lowest free slot (1 to <see cref="MaxPerMode"/>), or null when the mode already has the most.</summary>
    public static int? FreeSlot(IEnumerable<int> used)
    {
        var taken = used.ToHashSet();
        for (var slot = 1; slot <= MaxPerMode; slot++) if (!taken.Contains(slot)) return slot;
        return null;
    }

    /// <summary>
    /// A preset's distance under the member's plan now. Never wider than the preset and never removed: a distance the plan
    /// doesn't allow is narrowed to the plan's maximum (<paramref name="narrowed"/>), so a downgrade never broadens results.
    /// Out of range (not 1–500 km) gives null with <paramref name="invalid"/>.
    /// </summary>
    public static int? Distance(int? km, PlanTier tier, out bool narrowed, out bool invalid)
    {
        (narrowed, invalid) = (false, false);
        if (km is not { } value) return null;
        if (value is < 1 or > MatchPolicy.MaxDistanceKm) { invalid = true; return null; }
        var snapped = LocationPrivacy.Snap(value)!.Value;
        if (snapped <= LocationPrivacy.MaxFor(tier)) return snapped;
        narrowed = true;
        return LocationPrivacy.MaxFor(tier);
    }
}
