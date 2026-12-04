namespace Swoovr.Contracts;

/// <summary>Configurable option lists (D138).</summary>
public sealed record OptionView(string Id, string Label);
/// <param name="Pronouns">Issue 389 (D382): the pronoun list; "self" is Self-describe (own words, up to 50 characters).</param>
/// <param name="ShowMe">D382 (Q181.1 A): the Dating "show me" choices (Man, Woman, Non-binary, Another gender). "Man" includes Trans man
/// and "Woman" includes Trans woman.</param>
public sealed record ProfileOptionsView(IReadOnlyList<OptionView> Genders, IReadOnlyList<OptionView> Orientations,
    IReadOnlyList<OptionView>? Pronouns = null, IReadOnlyList<OptionView>? ShowMe = null);

/// <summary>
/// The member's identity details (D138): gender (description only for "another"), pronouns, orientation, what shows
/// publicly, whether the age shows (D139), and Dating's reciprocal "show me" (gender ids).
/// </summary>
/// <param name="Pronouns">The pronouns as others see them (the option's label, or the member's own words with "self").</param>
/// <param name="PronounId">Issue 389 (D382): the pronoun option id; "self" for Self-describe.</param>
/// <param name="ShowPronouns">D382 (Q181.6 A): pronouns have their own switch.</param>
public sealed record IdentityView(string? Gender, string? GenderDescription, string? Pronouns, string? Orientation, bool ShowGender, bool ShowOrientation,
    bool ShowAge, IReadOnlyList<string> DatingShowMe, string? PronounId = null, bool ShowPronouns = true);
/// <summary>
/// D382: PronounId picks an option; with "self", Pronouns holds the member's own words. An older client that sends only
/// Pronouns (free text) gets the matching option, else Self-describe. ShowPronouns null keeps the current switch.
/// </summary>
public sealed record IdentityUpdate(string? Gender, string? GenderDescription, string? Pronouns, string? Orientation, bool ShowGender, bool ShowOrientation,
    bool ShowAge, IReadOnlyList<string>? DatingShowMe, string? PronounId = null, bool? ShowPronouns = null);

/// <summary>
/// One mode's filters (D137, D347). Every tier: age range, required chips ("any" or "all"), excluded chips (reciprocal,
/// D140), ID Verified only, visitors ("both", "current", "upcoming", "neither") and MaxDistanceKm from DistanceOptions
/// (5, 10, 25 and 50 km; plus 100, 250 and 500 km on paid tiers). Plus: Sort "compatibility". PlusAvailable says
/// whether the member's plan includes Plus (entitlement service, D151).
/// </summary>
/// <param name="Details">D472 (#682): Must have and Must not have on profile details, as saved and still usable (a criterion
/// whose detail or option is no longer filterable is left out, and dropped on the next save).</param>
/// <param name="DetailOptions">D472: the details this mode can filter on (Filterable and allowed in the mode), with the
/// options a filter may choose. Never anyone's answers.</param>
/// <param name="PhotoVerifiedOnly">D486 (DEFAULT, #718): only people whose Photo Verified badge is current (verified and
/// before its 12-month end, D469). Trailing so older clients keep working.</param>
/// <param name="AvailableNow">D526 (Q210.3 A, #59): only people whose "Available for…" status is active in this mode. Every tier.</param>
/// <param name="HideDeclined">D536 (DEFAULT, #834): leave out people whose request to this member, in this mode, this
/// member declined. Off by default. Never about anyone declining this member.</param>
/// <param name="Activity">Issue 830 (D544): "all", "online", "24h", "3d", "7d", "14d" or "30d". Every plan.</param>
/// <param name="ActivityOptions">D544: the activity values this member can use now (their own switches decide, mutually);
/// just "all" when they don't take part or the host doesn't offer it.</param>
public sealed record FilterView(string Mode, int? MinAge, int? MaxAge, IReadOnlyList<Guid> RequiredChips, string RequiredMatch, IReadOnlyList<Guid> ExcludedChips,
    bool IdVerifiedOnly, string Visitors, int? MaxDistanceKm, string Sort, bool PlusAvailable, IReadOnlyList<int>? DistanceOptions = null,
    IReadOnlyList<DetailFilter>? Details = null, IReadOnlyList<DetailFilterChoice>? DetailOptions = null, bool PhotoVerifiedOnly = false, bool AvailableNow = false,
    bool HideDeclined = false, string Activity = "all", IReadOnlyList<string>? ActivityOptions = null);
/// <param name="Details">D472: the detail criteria (at most 5). Null keeps the saved ones (a client that predates them);
/// an empty list clears them.</param>
/// <param name="PhotoVerifiedOnly">D486 (DEFAULT, #718): Photo Verified only. Null keeps the saved choice (a client that
/// predates it).</param>
/// <param name="AvailableNow">D526 (Q210.3 A): Available now. Null keeps the saved choice (a client that predates it).</param>
/// <param name="HideDeclined">D536 (DEFAULT, #834): Hide people I've declined. Null keeps the saved choice.</param>
/// <param name="Activity">Issue 830 (D544): the activity filter. Null keeps the saved choice.</param>
public sealed record FilterUpdate(int? MinAge, int? MaxAge, IReadOnlyList<Guid>? RequiredChips, string? RequiredMatch, IReadOnlyList<Guid>? ExcludedChips,
    bool IdVerifiedOnly, string? Visitors, int? MaxDistanceKm, string? Sort, IReadOnlyList<DetailFilter>? Details = null, bool? PhotoVerifiedOnly = null, bool? AvailableNow = null,
    bool? HideDeclined = null, string? Activity = null);

/// <summary>
/// D472 (#682): one detail filter. Mode is "must" (the person's saved answer includes any of Options) or "mustNot" (it
/// includes none of them). Viewer-only; an unanswered detail never excludes anyone; yes/no details use "yes" and "no".
/// </summary>
public sealed record DetailFilter(string Detail, string Mode, IReadOnlyList<string> Options);
/// <summary>D472: a detail a mode can filter on, its category (for grouping) and the options a filter may choose.</summary>
public sealed record DetailFilterChoice(string Detail, string Label, string Category, string CategoryLabel, IReadOnlyList<ProfileDetailOption> Options);
