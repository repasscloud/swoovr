using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Profiles;

/// <summary>
/// D538 (DEFAULT, #837): a member's private Explore filter presets, per mode. Save takes the filter values the member
/// sends (the form as it stands) and stores the member-settable fields as a versioned JSON snapshot, so fields added to
/// the filter later are carried without a schema change. Apply never saves anything: it returns the preset checked
/// against the mode's current filter fields and the member's plan today, and says what couldn't be applied as saved.
/// The member then saves through the ordinary filter save, which checks everything again. Presets are never shared,
/// never read by Explore or ranking, and only ever answered to the member who saved them.
/// </summary>
public static class FilterPresetEndpoints
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The snapshot's fields: everything a member can set (FilterUpdate) that the filter form reads back (FilterView), by
    /// wire name. Server-owned values (the mode, PlusAvailable, the allowed distances and detail choices) are never stored.
    /// A field added to both records later is carried with no change here.
    /// </summary>
    public static readonly IReadOnlyList<string> Fields = typeof(FilterUpdate).GetProperties().Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))
        .Intersect(typeof(FilterView).GetProperties().Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))).ToList();

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api/me/modes/{modeId}/filter-presets").RequireAuthorization();
        api.MapGet("", async (string modeId, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, token);
            if (denied is not null) return denied;
            var tier = await Moderation.Entitlements.TierAsync(accounts.Db!, current!.Profile!, clock.GetUtcNow(), token);
            return Results.Ok(await ListAsync(accounts.Db!, current.Profile!.AccountId, modeId, tier, token));
        });
        api.MapPost("", async (string modeId, NewFilterPreset request, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration, TimeProvider clock,
            CancellationToken token) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, token);
            if (denied is not null) return denied;
            var (db, now) = (accounts.Db!, clock.GetUtcNow());
            if (!await db.ConnectionModes.AnyAsync(m => m.Id == modeId && m.Available, token)) return UnknownMode();
            var tier = await Moderation.Entitlements.TierAsync(db, current!.Profile!, now, token);
            var outcome = await CreateAsync(db, current.Profile!.AccountId, modeId, request.Name, request.Filter, await ChipsAsync(db, modeId, token), tier, now, token,
                ProfileEndpoints.ActivityOptions(configuration, current.Profile!));
            return outcome.Result;
        });
        api.MapPut("/{id:guid}", async (string modeId, Guid id, FilterPresetRename request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, token);
            if (denied is not null) return denied;
            return (await RenameAsync(accounts.Db!, current!.Profile!.AccountId, modeId, id, request.Name, request.Revision, clock.GetUtcNow(), token)).Result;
        });
        api.MapDelete("/{id:guid}", async (string modeId, Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, token);
            if (denied is not null) return denied;
            var me = current!.Profile!.AccountId;
            // Works whether or not the mode is still offered, so a member can always tidy their own list.
            await accounts.Db!.FilterPresets.Where(p => p.Id == id && p.AccountId == me && p.ModeId == modeId).ExecuteDeleteAsync(token);
            return Results.Ok(await ListAsync(accounts.Db!, me, modeId, await Moderation.Entitlements.TierAsync(accounts.Db!, current.Profile!, clock.GetUtcNow(), token), token));
        });
        api.MapPost("/{id:guid}/apply", async (string modeId, Guid id, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration, TimeProvider clock,
            CancellationToken token) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, token);
            if (denied is not null) return denied;
            var (db, now, me) = (accounts.Db!, clock.GetUtcNow(), current!.Profile!.AccountId);
            if (!await db.ConnectionModes.AnyAsync(m => m.Id == modeId && m.Available, token)) return UnknownMode();
            var preset = await db.FilterPresets.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id && p.AccountId == me && p.ModeId == modeId, token);
            if (preset is null) return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That preset isn't available.");
            var tier = await Moderation.Entitlements.TierAsync(db, current.Profile!, now, token);
            var (view, notices) = Restore(preset.Snapshot, modeId, await ChipsAsync(db, modeId, token), tier, ProfileEndpoints.ActivityOptions(configuration, current.Profile!));
            if (view is null) return Problem(StatusCodes.Status422UnprocessableEntity, ProblemCodes.InvalidFilter, "This preset can't be read. Delete it and save a new one.");
            return Results.Ok(new FilterPresetApplied(View(preset), view with { ActivityOptions = ProfileEndpoints.OfferedActivityOptions(configuration, current.Profile!) }, notices));
        });
    }

    public sealed record Outcome(IResult Result, FilterPresetView? Preset = null);

    public static FilterPresetView View(FilterPreset p) => new(p.Id, p.Name, p.Revision, p.UpdatedAt);

    public static async Task<FilterPresetList> ListAsync(SwoovrDbContext db, Guid account, string modeId, PlanTier tier, CancellationToken token) =>
        new(modeId, (await db.FilterPresets.AsNoTracking().Where(p => p.AccountId == account && p.ModeId == modeId).OrderBy(p => p.CreatedAt).ThenBy(p => p.Slot)
            .ToListAsync(token)).Select(View).ToList(), FilterPresetPolicy.MaxPerMode, FilterPresetPolicy.CanSave(tier));

    public static async Task<IReadOnlySet<Guid>> ChipsAsync(SwoovrDbContext db, string modeId, CancellationToken token) =>
        (await db.ModeIntentions.Where(i => i.ModeId == modeId && i.Available).Select(i => i.Id).ToListAsync(token)).ToHashSet();

    /// <summary>
    /// Saves a new preset (Plus or Premium, D137, Q223). The values must already be a filter the member could save today: anything the plan doesn't
    /// include, or that no longer fits the filter's rules, is refused rather than stored differently. The database holds
    /// the limit (a unique slot per mode) and the unique name, so two saves at once can't pass either.
    /// </summary>
    public static async Task<Outcome> CreateAsync(SwoovrDbContext db, Guid account, string modeId, string? rawName, FilterUpdate? filter,
        IReadOnlySet<Guid> chips, PlanTier tier, DateTimeOffset now, CancellationToken token, IReadOnlyList<string>? activityOptions = null)
    {
        if (BadName(rawName, out var name) is { } refused) return new(refused);
        // D137, Q223 223.1 A (CONFIRMED): saving presets is part of both paid plans, Plus and Premium.
        if (!FilterPresetPolicy.CanSave(tier)) return new(Problem(StatusCodes.Status403Forbidden, ProblemCodes.PlusRequired, "Saving filter presets is part of Plus and Premium."));
        if (filter is null) return new(Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidFilter, "Send the filters to save."));
        var snapshot = Pick((JsonObject)JsonSerializer.SerializeToNode(filter, Web)!);
        var (view, notices) = Restore(snapshot.ToJsonString(), modeId, chips, tier, activityOptions);
        // A setting this version doesn't store is simply not kept; anything else that wouldn't apply as sent is refused.
        var notice = notices.FirstOrDefault(n => n.Code != "unknown");
        if (view is null || notice is not null)
            return new(notice?.Code.StartsWith("plan-", StringComparison.Ordinal) == true
                ? Problem(StatusCodes.Status403Forbidden, ProblemCodes.PlusRequired, notice.Text)
                : Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidFilter, notice?.Text ?? "Check the filter values."));
        var stored = Pick((JsonObject)JsonSerializer.SerializeToNode(view, Web)!).ToJsonString();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var existing = await db.FilterPresets.AsNoTracking().Where(p => p.AccountId == account && p.ModeId == modeId).Select(p => new { p.Slot, p.NameKey }).ToListAsync(token);
            if (existing.Any(p => p.NameKey == FilterPresetPolicy.Key(name))) return new(NameTaken());
            if (FilterPresetPolicy.FreeSlot(existing.Select(p => p.Slot)) is not { } slot) return new(Limit());
            var preset = new FilterPreset
            {
                Id = Guid.NewGuid(), AccountId = account, ModeId = modeId, Name = name, NameKey = FilterPresetPolicy.Key(name), Slot = slot, Snapshot = stored,
                SchemaVersion = FilterPresetPolicy.SchemaVersion, Revision = 1, CreatedAt = now, UpdatedAt = now,
            };
            db.FilterPresets.Add(preset);
            try
            {
                await db.SaveChangesAsync(token);
                return new(Results.Ok(View(preset)), View(preset));
            }
            catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } unique)
            {
                db.Entry(preset).State = EntityState.Detached;
                if (unique.ConstraintName?.Contains("name_key", StringComparison.Ordinal) == true) return new(NameTaken());
                // Another save took this slot at the same moment: look again.
            }
        }
        return new(Limit());
    }

    /// <summary>Renames a preset, only from the revision the member last saw (a rename in another tab or device wins until reloaded).</summary>
    public static async Task<Outcome> RenameAsync(SwoovrDbContext db, Guid account, string modeId, Guid id, string? rawName, int revision, DateTimeOffset now, CancellationToken token)
    {
        if (BadName(rawName, out var name) is { } refused) return new(refused);
        var key = FilterPresetPolicy.Key(name);
        if (await db.FilterPresets.AnyAsync(p => p.AccountId == account && p.ModeId == modeId && p.NameKey == key && p.Id != id, token)) return new(NameTaken());
        int changed;
        try
        {
            changed = await db.FilterPresets.Where(p => p.Id == id && p.AccountId == account && p.ModeId == modeId && p.Revision == revision)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.Name, name).SetProperty(p => p.NameKey, key).SetProperty(p => p.Revision, p => p.Revision + 1).SetProperty(p => p.UpdatedAt, now), token);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation) { return new(NameTaken()); }
        var preset = await db.FilterPresets.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id && p.AccountId == account && p.ModeId == modeId, token);
        if (preset is null) return new(Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That preset isn't available."));
        if (changed != 1) return new(Problem(StatusCodes.Status409Conflict, ProblemCodes.RevisionConflict, "This preset changed somewhere else. Reload your presets and try again."));
        return new(Results.Ok(View(preset)), View(preset));
    }

    /// <summary>
    /// A stored snapshot as it applies now, field by field over this mode's default filters: a field this version doesn't
    /// have, or whose value no longer reads, is ignored and said so. Then the filter's rules and the member's plan today:
    /// intentions and profile details no longer offered are left out, a distance the plan doesn't include is narrowed to
    /// the plan's maximum (never removed), and Most in common first without Plus becomes most recent. Every change is a
    /// notice; nothing is changed silently. Null when the snapshot isn't a JSON object.
    /// </summary>
    /// <param name="activityOptions">Issue 830 (D544): the activity values the member can use now. A preset's activity filter they
    /// can't use (they turned their own switches off) becomes All, with a notice. Null accepts any known value.</param>
    public static (FilterView? View, List<FilterPresetNotice> Notices) Restore(string snapshot, string modeId, IReadOnlySet<Guid> chips, PlanTier tier,
        IReadOnlyList<string>? activityOptions = null)
    {
        var notices = new List<FilterPresetNotice>();
        JsonObject? stored;
        try { stored = JsonNode.Parse(snapshot) as JsonObject; }
        catch (JsonException) { stored = null; }
        if (stored is null) return (null, notices);
        var merged = (JsonObject)JsonSerializer.SerializeToNode(MatchingEndpoints.View(null, modeId, tier), Web)!;
        var (unknown, invalid) = (false, false);
        foreach (var (key, value) in stored)
        {
            var field = Fields.FirstOrDefault(f => string.Equals(f, key, StringComparison.OrdinalIgnoreCase));
            if (field is null) { unknown = true; continue; }
            if (value is null && merged[field] is null) continue;
            var trial = (JsonObject)merged.DeepClone();
            trial[field] = value?.DeepClone();
            try { if (trial.Deserialize<FilterView>(Web) is not null) merged = trial; }
            catch (Exception error) when (error is JsonException or NotSupportedException or InvalidOperationException or FormatException) { invalid |= value is not null; }
        }
        var view = merged.Deserialize<FilterView>(Web)!;

        string Choose(string? value, string fallback, params string[] allowed)
        {
            var match = allowed.FirstOrDefault(a => string.Equals(a, value, StringComparison.OrdinalIgnoreCase));
            invalid |= match is null;
            return match ?? fallback;
        }
        var requiredMatch = Choose(view.RequiredMatch, "any", "any", "all");
        var visitors = Choose(view.Visitors, "both", "both", "current", "upcoming", "neither");
        var sort = Choose(view.Sort, "recent", "recent", "compatibility");
        if (sort == "compatibility" && tier < PlanTier.Plus)
        {
            sort = "recent";
            notices.Add(new("plan-sort", "Most in common first is part of Plus, so people are shown most recent first."));
        }
        var (minAge, maxAge) = (view.MinAge, view.MaxAge);
        if (minAge is < MatchPolicy.MinAge or > MatchPolicy.MaxAge || maxAge is < MatchPolicy.MinAge or > MatchPolicy.MaxAge || minAge > maxAge) { (minAge, maxAge) = (null, null); invalid = true; }

        var required = (view.RequiredChips ?? []).Distinct().ToList();
        var excluded = (view.ExcludedChips ?? []).Distinct().ToList();
        var gone = required.Count(c => !chips.Contains(c)) + excluded.Count(c => !chips.Contains(c));
        required = required.Where(chips.Contains).ToList(); excluded = excluded.Where(chips.Contains).ToList();
        if (required.Intersect(excluded).Any()) { required = required.Except(excluded).ToList(); invalid = true; }
        if (required.Count > MatchPolicy.MaxRequiredChips || excluded.Count > MatchPolicy.MaxExcludedChips)
        {
            (required, excluded) = (required.Take(MatchPolicy.MaxRequiredChips).ToList(), excluded.Take(MatchPolicy.MaxExcludedChips).ToList());
            invalid = true;
        }
        if (gone > 0) notices.Add(new("chips-gone", gone == 1
            ? "One intention in this preset isn't offered in this mode any more, so it was left out."
            : $"{gone} intentions in this preset aren't offered in this mode any more, so they were left out."));

        var distance = FilterPresetPolicy.Distance(view.MaxDistanceKm, tier, out var narrowed, out var badDistance);
        invalid |= badDistance;
        if (narrowed) notices.Add(new("plan-distance", $"Distances over {LocationPrivacy.FreeMaxKm} km are part of Plus, so the distance is set to {distance} km."));

        var saved = (view.Details ?? []).Where(d => d is not null).Select(d => new DetailCriterion(d.Detail ?? "", d.Mode ?? "", d.Options ?? [])).ToList();
        var usable = DetailFilterPolicy.Usable(saved, modeId);
        if (Key(usable) != Key(saved)) notices.Add(new("details-gone", "Some profile detail filters in this preset can't be used in this mode any more, so they were left out."));

        var activity = view.Activity ?? ActivityPolicy.All;
        if (!ActivityPolicy.Known(activity)) { activity = ActivityPolicy.All; invalid = true; }
        else if (activity != ActivityPolicy.All && activityOptions is not null && !activityOptions.Contains(activity))
        {
            activity = ActivityPolicy.All;
            notices.Add(new("activity-off", "This preset filters by activity, which needs your own activity settings on your profile, so it shows everyone."));
        }

        if (invalid) notices.Add(new("invalid", "Some values in this preset no longer fit the filter rules, so they were left out. Check the filters before you save."));
        if (unknown) notices.Add(new("unknown", "Some settings in this preset no longer exist, so they were ignored."));
        return (view with
        {
            MinAge = minAge, MaxAge = maxAge, RequiredChips = required, RequiredMatch = requiredMatch, ExcludedChips = excluded, Visitors = visitors,
            MaxDistanceKm = distance, Sort = sort, Details = usable.Select(c => new DetailFilter(c.Detail, c.Mode, c.Options)).ToList(),
            Activity = activity, ActivityOptions = activityOptions,
        }, notices);
    }

    private static string Key(IEnumerable<DetailCriterion> criteria) =>
        string.Join(";", criteria.Select(c => $"{c.Detail}|{c.Mode}|{string.Join(",", (c.Options ?? []).Order())}").Order());

    /// <summary>Only the snapshot's fields, by their wire names.</summary>
    private static JsonObject Pick(JsonObject values)
    {
        var picked = new JsonObject();
        foreach (var field in Fields) if (values.TryGetPropertyValue(field, out var value)) picked[field] = value?.DeepClone();
        return picked;
    }

    private static IResult? BadName(string? raw, out string name) => FilterPresetPolicy.Name(raw, out name) switch
    {
        PresetNameError.None => null,
        PresetNameError.Empty => Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Give the preset a name."),
        PresetNameError.TooLong => Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, $"Use up to {FilterPresetPolicy.NameMax} characters."),
        _ => Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Use letters, numbers, spaces and punctuation only."),
    };

    private static IResult NameTaken() => Problem(StatusCodes.Status409Conflict, ProblemCodes.PresetNameTaken, "You already have a preset with that name in this mode.");
    private static IResult Limit() => Problem(StatusCodes.Status409Conflict, ProblemCodes.PresetLimit, $"You can keep up to {FilterPresetPolicy.MaxPerMode} presets in each mode. Delete one first.");
    private static IResult UnknownMode() => Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownMode, "That connection mode isn't available.");
}
