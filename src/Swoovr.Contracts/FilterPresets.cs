namespace Swoovr.Contracts;

/// <summary>D538 (DEFAULT, #837): one of the member's private filter presets in a mode (never anyone else's).</summary>
/// <param name="Revision">Send it back with a rename; a rename naming an older revision is refused (revision-conflict).</param>
public sealed record FilterPresetView(Guid Id, string Name, int Revision, DateTimeOffset UpdatedAt);

/// <summary>D538: a mode's presets, oldest first, and how many a mode may hold.</summary>
/// <param name="CanSave">Saving a new preset is part of Plus and Premium (D137 "saved searches", Q223); presets already
/// saved stay listed, applicable, renamable and deletable after the paid plan lapses.</param>
public sealed record FilterPresetList(string Mode, IReadOnlyList<FilterPresetView> Presets, int Max, bool CanSave = false);

/// <summary>D538: saves the given filter values (the form as it stands, saved or not) as a new preset.</summary>
public sealed record NewFilterPreset(string? Name, FilterUpdate? Filter);

/// <summary>D538: renames a preset; <paramref name="Revision"/> is the revision the member last saw.</summary>
public sealed record FilterPresetRename(string? Name, int Revision);

/// <summary>
/// D538: a preset as it applies now. <paramref name="Filter"/> holds the preset's values checked against the mode's
/// current filter fields and the member's plan today; nothing is saved until the member saves the filters.
/// <paramref name="Notices"/> says what couldn't be applied as saved, and what happened instead.
/// </summary>
public sealed record FilterPresetApplied(FilterPresetView Preset, FilterView Filter, IReadOnlyList<FilterPresetNotice> Notices);

/// <summary>
/// D538: one thing in a preset that couldn't be applied as saved. Codes: plan-distance, plan-sort (the plan no longer
/// includes it), chips-gone, details-gone (no longer offered in this mode), invalid (a value that no longer fits the
/// filter's rules), unknown (a setting this version doesn't have).
/// </summary>
public sealed record FilterPresetNotice(string Code, string Text);
