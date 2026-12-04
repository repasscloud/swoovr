using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Profiles;

/// <summary>
/// Identity details and Dating's "show me" (D138), and per-mode filters (D137) with Plus filters answered by the
/// entitlement service (D151). The matching itself (reciprocal rules and filters) runs in ProfileEndpoints through
/// <see cref="MatchPolicy"/>; this holds the member's own settings.
/// </summary>
public static class MatchingEndpoints
{
    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapGet("/profile-options", async (ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken) =>
        {
            var (_, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var options = await accounts.Db!.ProfileOptions.Where(o => o.Available).OrderBy(o => o.SortOrder).ToListAsync(cancellationToken);
            return Results.Ok(new ProfileOptionsView(
                options.Where(o => o.Kind == "gender").Select(o => new OptionView(o.Id, o.Label)).ToList(),
                options.Where(o => o.Kind == "orientation").Select(o => new OptionView(o.Id, o.Label)).ToList(),
                // Issue 389 (D382): the pronoun list, and the Dating "show me" choices (Q181.1 A).
                options.Where(o => o.Kind == "pronoun").Select(o => new OptionView(o.Id, o.Label)).ToList(),
                options.Where(o => o.Kind == "gender" && MatchPolicy.ShowMeOption(o.Id)).Select(o => new OptionView(o.Id, o.Label)).ToList()));
        });
        api.MapGet("/me/identity", async (ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            return Results.Ok(View(await IdentityAsync(accounts.Db!, current!.Profile!.AccountId, cancellationToken), await ProfileEndpoints.GenderLabelsAsync(accounts.Db!, cancellationToken)));
        });
        api.MapPut("/me/identity", async (IdentityUpdate update, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (db, now, id) = (accounts.Db!, clock.GetUtcNow(), current!.Profile!.AccountId);
            var options = await db.ProfileOptions.Where(o => o.Available).ToListAsync(cancellationToken);
            var identity = await db.MemberIdentities.FindAsync([id], cancellationToken);
            if (identity is null) db.MemberIdentities.Add(identity = new MemberIdentity { AccountId = id });
            // Issue 389 (D382): a pronoun option, with own words only for Self-describe. An older client sends free text only,
            // which maps to the matching option or Self-describe (Q181.6 A).
            var (pronounId, pronouns) = Blank(update.PronounId) is { } chosen
                ? (chosen, chosen == MatchPolicy.SelfDescribe ? Blank(update.Pronouns) : null)
                : MatchPolicy.Pronoun(update.Pronouns, options);
            var candidate = new MemberIdentity
            {
                AccountId = id, GenderId = Blank(update.Gender), GenderDescription = update.Gender == "another" ? Blank(update.GenderDescription) : null,
                PronounId = pronounId, Pronouns = pronouns, OrientationId = Blank(update.Orientation), ShowGender = update.ShowGender, ShowOrientation = update.ShowOrientation,
                ShowAge = update.ShowAge, DatingShowMe = (update.DatingShowMe ?? []).Distinct().ToList(),
                // D382: a client that predates the pronoun switch (null) had one "Show my gender and pronouns" toggle, so turning it
                // off hides pronouns too and turning it on keeps the current switch (PR #392 review).
                ShowPronouns = update.ShowPronouns ?? (update.ShowGender && identity.ShowPronouns),
            };
            var check = MatchPolicy.Check(candidate, options.Where(o => o.Kind == "gender").Select(o => o.Id).ToHashSet(),
                options.Where(o => o.Kind == "orientation").Select(o => o.Id).ToHashSet(), options.Where(o => o.Kind == "pronoun").Select(o => o.Id).ToHashSet());
            if (check == FilterError.TextTooLong)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidProfile, $"Keep your pronouns to {MatchPolicy.PronounsMax} characters.");
            if (check != FilterError.None)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidProfile, "Check the options you picked.");
            // Issue 568 (PR 582 review): "Profile updated" moves only when what others see changes, never for a hidden value.
            var labels = await ProfileEndpoints.GenderLabelsAsync(db, cancellationToken);
            var orientations = await db.ProfileOptions.Where(o => o.Kind == "orientation").ToDictionaryAsync(o => o.Id, o => o.Label, cancellationToken);
            if (ProfileEndpoints.Public(identity, 0, labels) != ProfileEndpoints.Public(candidate, 0, labels)) identity.PresentationChangedAt = now;
            if (ProfileEndpoints.OrientationIn("dating", identity, orientations) != ProfileEndpoints.OrientationIn("dating", candidate, orientations)) identity.OrientationChangedAt = now;
            // Issue 835 (D542): gender, pronouns, age or orientation as shown changed, so the member made a meaningful update.
            // PR 912 review round 3: only where it shows: presentation in any enabled, visible mode; orientation only in an
            // enabled, visible Dating mode (D175: orientation is Dating-only).
            await IdentityShownChangedAsync(db, id, identity.PresentationChangedAt == now, identity.OrientationChangedAt == now, now, cancellationToken);
            (identity.GenderId, identity.GenderDescription, identity.PronounId, identity.Pronouns, identity.OrientationId, identity.ShowGender, identity.ShowOrientation, identity.ShowAge,
                identity.ShowPronouns, identity.DatingShowMe, identity.UpdatedAt) = (candidate.GenderId, candidate.GenderDescription, candidate.PronounId, candidate.Pronouns,
                candidate.OrientationId, candidate.ShowGender, candidate.ShowOrientation, candidate.ShowAge, candidate.ShowPronouns, candidate.DatingShowMe, now);
            // The audit says the identity changed, never what it says (gender and orientation are sensitive).
            Audit.Record(db, now, id, "account", "identity.updated", "account", id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(View(identity, options.Where(o => o.Kind == "pronoun").ToDictionary(o => ProfileEndpoints.PronounKey + o.Id, o => o.Label)));
        });
        api.MapGet("/me/modes/{modeId}/filters", async (string modeId, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration, TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            if (!await db.ConnectionModes.AnyAsync(m => m.Id == modeId && m.Available, cancellationToken))
                return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownMode, "That connection mode isn't available.");
            var filter = await db.ModeFilters.FindAsync([current!.Profile!.AccountId, modeId], cancellationToken);
            return Results.Ok(View(filter, modeId, await Moderation.Entitlements.TierAsync(db, current.Profile, clock.GetUtcNow(), cancellationToken),
                ProfileEndpoints.OfferedActivityOptions(configuration, current.Profile)));
        });
        api.MapPut("/me/modes/{modeId}/filters", async (string modeId, FilterUpdate update, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (db, now, id) = (accounts.Db!, clock.GetUtcNow(), current!.Profile!.AccountId);
            if (!await db.ConnectionModes.AnyAsync(m => m.Id == modeId && m.Available, cancellationToken))
                return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownMode, "That connection mode isn't available.");
            // #90: filter changes are limited per hour so they can't be used to narrow down where someone lives.
            if (await Searches.LimitedAsync(db, id, "filter", now, cancellationToken) is { } limited) return limited;
            if (!Enum.TryParse<ChipMatch>(update.RequiredMatch ?? "any", true, out var match) || !Enum.IsDefined(match)
                || !Enum.TryParse<VisitorVisibility>(update.Visitors ?? "both", true, out var visitors) || !Enum.IsDefined(visitors)
                || !Enum.TryParse<ExploreSort>(update.Sort ?? "recent", true, out var sort) || !Enum.IsDefined(sort)
                || new[] { update.RequiredMatch, update.Visitors, update.Sort }.Any(v => int.TryParse(v, out _)))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidFilter, "Check the filter values.");
            // Issue 830 (D544): an activity filter only from the values this member can use now (their own switches, mutually).
            var activityOptions = ProfileEndpoints.ActivityOptions(configuration, current.Profile);
            if (!ActivityPolicy.Known(update.Activity))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidFilter, "Check the filter values.");
            if (update.Activity is { } wanted && !activityOptions.Contains(wanted))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidFilter, wanted == ActivityPolicy.Online
                    ? "Turn on Show when I'm online and Include me in activity filters in your profile first."
                    : "Turn on Show my recent activity and Include me in activity filters in your profile first.");
            var candidate = new ModeFilter
            {
                AccountId = id, ModeId = modeId, MinAge = update.MinAge, MaxAge = update.MaxAge, RequiredChips = (update.RequiredChips ?? []).Distinct().ToList(),
                RequiredMatch = match, ExcludedChips = (update.ExcludedChips ?? []).Distinct().ToList(), IdVerifiedOnly = update.IdVerifiedOnly, Visitors = visitors,
                // #90: a distance snaps to its band (5, 10, 25, 50, 100, 250 or 500 km).
                MaxDistanceKm = update.MaxDistanceKm is { } km and >= 1 and <= MatchPolicy.MaxDistanceKm ? LocationPrivacy.Snap(km) : update.MaxDistanceKm, Sort = sort, UpdatedAt = now,
            };
            // D472 (#682): detail criteria are checked against the catalogue (Filterable and allowed in this mode) and refused
            // otherwise. A client that doesn't send them (null) keeps the saved ones, minus any no longer usable.
            List<DetailCriterion> criteria;
            if (update.Details is { } details)
            {
                if (DetailFilterPolicy.Check(details.Select(d => new DetailCriterion(d.Detail, d.Mode, d.Options ?? [])).ToList(), modeId, out criteria) != DetailFilterError.None)
                    return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidFilter,
                        $"Check the detail filters: up to {DetailFilterPolicy.MaxCriteria}, each on a detail this mode can filter on, never the same choice in both.");
            }
            else criteria = DetailFilterPolicy.Usable(DetailFilterPolicy.Parse(await db.ModeFilters.AsNoTracking().Where(f => f.AccountId == id && f.ModeId == modeId)
                .Select(f => f.DetailCriteria).FirstOrDefaultAsync(cancellationToken)), modeId);
            var chips = (await db.ModeIntentions.Where(i => i.ModeId == modeId && i.Available).Select(i => i.Id).ToListAsync(cancellationToken)).ToHashSet();
            var tier = await Moderation.Entitlements.TierAsync(db, current.Profile, now, cancellationToken);
            var saved = await db.ModeFilters.AsNoTracking().Where(f => f.AccountId == id && f.ModeId == modeId).Select(f => f.MaxDistanceKm).FirstOrDefaultAsync(cancellationToken);
            switch (MatchPolicy.Check(candidate, chips, tier, saved))
            {
                case FilterError.None: break;
                case FilterError.PlusRequired: return Problem(StatusCodes.Status403Forbidden, ProblemCodes.PlusRequired,
                    candidate.MaxDistanceKm > LocationPrivacy.MaxFor(tier) ? $"Distances over {LocationPrivacy.FreeMaxKm} km are part of Plus." : "That filter is part of Plus.");
                default: return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidFilter, "Check the filter values.");
            }
            var filter = await db.ModeFilters.FindAsync([id, modeId], cancellationToken);
            if (filter is null) db.ModeFilters.Add(filter = new ModeFilter { AccountId = id, ModeId = modeId });
            (filter.MinAge, filter.MaxAge, filter.RequiredChips, filter.RequiredMatch, filter.ExcludedChips, filter.IdVerifiedOnly, filter.Visitors, filter.MaxDistanceKm,
                filter.Sort, filter.UpdatedAt) = (candidate.MinAge, candidate.MaxAge, candidate.RequiredChips, match, candidate.ExcludedChips, candidate.IdVerifiedOnly,
                visitors, candidate.MaxDistanceKm, sort, now);
            // D486 (DEFAULT, #718): Photo Verified only. Null (a client that predates it) keeps the saved choice.
            filter.PhotoVerifiedOnly = update.PhotoVerifiedOnly ?? filter.PhotoVerifiedOnly;
            // D526 (Q210.3 A): Available now, every tier. Null keeps the saved choice.
            filter.AvailableNow = update.AvailableNow ?? filter.AvailableNow;
            filter.DetailCriteria = DetailFilterPolicy.Serialize(criteria);
            // D536 (DEFAULT, #834): Hide people I've declined. Null (a client that predates it) keeps the saved choice.
            filter.HideDeclined = update.HideDeclined ?? filter.HideDeclined;
            // D544: the activity filter, every plan. Null (a client that predates it) keeps the saved choice; All is stored as null.
            if (update.Activity is { } activity) filter.Activity = activity == ActivityPolicy.All ? null : activity;
            Audit.Record(db, now, id, "account", "filters.updated", "connection-mode", modeId);
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(View(filter, modeId, tier, ProfileEndpoints.OfferedActivityOptions(configuration, current.Profile)));
        });
    }

    /// <summary>
    /// Issue 835 (D542, PR 912 review round 3): an identity change others can see stamps the member's update, gated on the
    /// modes that show it: gender, pronouns and age in any enabled, visible mode; orientation only in an enabled, visible
    /// Dating mode (D175: orientation is Dating-only). Unsaved.
    /// </summary>
    public static async Task IdentityShownChangedAsync(SwoovrDbContext db, Guid account, bool presentation, bool orientation, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (presentation && await ProfilePrivacy.StampIfShownAsync(db, account, null, now, cancellationToken)) return;
        if (orientation) await ProfilePrivacy.StampIfShownAsync(db, account, [ConnectionModeIds.Dating], now, cancellationToken);
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static async Task<MemberIdentity> IdentityAsync(SwoovrDbContext db, Guid account, CancellationToken cancellationToken) =>
        await db.MemberIdentities.FindAsync([account], cancellationToken) ?? new MemberIdentity { AccountId = account };

    private static IdentityView View(MemberIdentity i, IReadOnlyDictionary<string, string> labels) =>
        new(i.GenderId, i.GenderDescription, ProfileEndpoints.PronounText(i, labels), i.OrientationId, i.ShowGender, i.ShowOrientation, i.ShowAge, i.DatingShowMe, i.PronounId, i.ShowPronouns);

    /// <param name="activityOptions">Issue 830 (D544): the activity values the member can use now, or null where the host doesn't
    /// offer activity filters. A saved value outside them reads as All.</param>
    internal static FilterView View(ModeFilter? f, string modeId, PlanTier tier, IReadOnlyList<string>? activityOptions = null) => f is null
        ? new(modeId, null, null, [], "any", [], false, "both", null, "recent", tier >= PlanTier.Plus, LocationPrivacy.FilterOptions(tier), [], DetailChoices(modeId), false, false, HideDeclined: false,
            Activity: ActivityPolicy.All, ActivityOptions: activityOptions)
        : new(modeId, f.MinAge, f.MaxAge, f.RequiredChips, Wire(f.RequiredMatch), f.ExcludedChips, f.IdVerifiedOnly, Wire(f.Visitors), f.MaxDistanceKm, Wire(f.Sort), tier >= PlanTier.Plus,
            LocationPrivacy.FilterOptions(tier), Details(f), DetailChoices(modeId), f.PhotoVerifiedOnly, f.AvailableNow, HideDeclined: f.HideDeclined,
            Activity: f.Activity is { } a && activityOptions?.Contains(a) == true ? a : ActivityPolicy.All, ActivityOptions: activityOptions);

    /// <summary>D472: the saved detail criteria still usable in the filter's mode.</summary>
    internal static List<DetailFilter> Details(ModeFilter f) =>
        DetailFilterPolicy.Usable(DetailFilterPolicy.Parse(f.DetailCriteria), f.ModeId).Select(c => new DetailFilter(c.Detail, c.Mode, c.Options)).ToList();

    /// <summary>D472: the details a mode can filter on, with the options a filter may choose (catalogue data only).</summary>
    private static List<DetailFilterChoice> DetailChoices(string modeId)
    {
        var categories = ProfileAttributes.Categories.ToDictionary(c => c.Id, c => c.Label);
        return DetailFilterPolicy.EligibleDetails(modeId).Select(d => new DetailFilterChoice(d.Id, d.Label, d.Category, categories.GetValueOrDefault(d.Category, d.Category),
            DetailFilterPolicy.Options(d).Select(o => new ProfileDetailOption(o, d.Kind == AttributeKind.Boolean
                ? o == DetailFilterPolicy.Yes ? "Yes" : "No" : d.Options.First(x => x.Id == o).Label)).ToList())).ToList();
    }
}
