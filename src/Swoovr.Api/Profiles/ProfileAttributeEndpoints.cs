using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Profiles;

/// <summary>
/// Issue 448 (owner decision 27 November 2026, D457): optional, typed profile details. The catalogue lists only the details
/// members can use today (sensitive categories stay unavailable until reviewed). A member saves a detail once and chooses the
/// modes it's published in (none by default); other members see only what's published in a mode they're shown. Values are
/// never used for discovery, filters, ranking or scores. The audit records the detail's id, never its value.
/// D473 (#663): restricted details (sensitive identity and background, income) are listed, saved and shown only while
/// `Profiles:RestrictedDetails:Enabled`; they are sealed at rest, saved unpublished the first time, and a sensitive
/// identity detail needs the member's consent first (409 consent-required).
/// D473 part 2 (#663 §2): intimate details only while `Profiles:IntimateDetails:Enabled`; they need their own consent, the
/// member ID Verified now to add, change or publish one, Dating only, unpublished and connections only on the first save,
/// and they are shown only through <see cref="PublishedAsync"/> with an eligible <see cref="IntimateAudience"/>.
/// </summary>
public static class ProfileAttributeEndpoints
{
    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapGet("/profile-attributes", (IConfiguration configuration) =>
            Results.Ok(Catalogue(configuration.GetValue<bool>(RestrictedDetails.Switch), configuration.GetValue<bool>(RestrictedDetails.IntimateSwitch))));
        api.MapGet("/me/profile-attributes", async (ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            return Results.Ok(await MineAsync(accounts.Db!, current!.Profile!.AccountId, cancellationToken, RestrictedDetails.From(accounts.Services)));
        });
        api.MapPut("/me/profile-attributes/{id}", async (string id, ProfileDetailUpdate request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            return await SaveAsync(accounts.Db!, RestrictedDetails.From(accounts.Services), () => accounts.Services.GetRequiredService<Swoovr.Api.Moderation.TextHarmQueue>(),
                current!.Profile!.AccountId, id, request, clock.GetUtcNow(), cancellationToken);
        });
        api.MapDelete("/me/profile-attributes/{id}", async (string id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (db, me, now) = (accounts.Db!, current!.Profile!.AccountId, clock.GetUtcNow());
            var gone = await db.ProfileAttributeValues.AsNoTracking().Where(v => v.AccountId == me && v.AttributeId == id).Select(v => v.Modes).SingleOrDefaultAsync(cancellationToken);
            if (await db.ProfileAttributeValues.Where(v => v.AccountId == me && v.AttributeId == id).ExecuteDeleteAsync(cancellationToken) > 0)
            {
                // PR 912 review (D542): removing a published restricted detail is an update too (versions never hold it).
                if (gone is not null) await RestrictedChangedAsync(db, me, RestrictedDetails.From(accounts.Services), ProfileAttributes.Find(id), gone, [], true, now, cancellationToken);
                Audit.Record(db, now, me, "account", "profile.detail.removed", "profile-detail", id);
                await db.SaveChangesAsync(cancellationToken);
                await ProfilePrivacy.CaptureAsync(db, me, now, ProfileChangeOrigin.Member, cancellationToken);
            }
            return Results.Ok(await MineAsync(db, me, cancellationToken, RestrictedDetails.From(accounts.Services)));
        });
    }

    /// <summary>
    /// Saves one detail for the member (PUT /api/me/profile-attributes/{id}); refusals as problems. D473: restricted details
    /// need the flag and a configured key, a sensitive identity detail needs active consent (409 consent-required), the first
    /// save is never published, and the value is sealed. The audit records the detail's id only.
    /// </summary>
    public static async Task<IResult> SaveAsync(SwoovrDbContext db, RestrictedDetails restricted, Func<Swoovr.Api.Moderation.TextHarmQueue> screening, Guid me, string id,
        ProfileDetailUpdate request, DateTimeOffset now, CancellationToken token)
    {
        var definition = ProfileAttributes.Find(id);
        // D464 (PR 662 review): a prompt answer is read, counted and saved under the member's lifecycle lease, so two new
        // answers sent at once (two devices) are checked one after the other and can't pass the limit of three together.
        // D473: a restricted detail too, so a save racing a consent withdrawal can't keep a detail without consent.
        await using var answers = definition?.Category == "prompts" || definition?.Restricted == true ? await AccountLifecycleLease.AcquireAsync(db, me, token) : null;
        var existing = await db.ProfileAttributeValues.SingleOrDefaultAsync(v => v.AccountId == me && v.AttributeId == id, token);
        var previous = existing is null ? null : restricted.Read(existing);
        var refusal = ProfileAttributes.Check(id, request.Value, request.Modes, out var canonical, out var modes,
            previous is null ? null : ProfileAttributes.OptionIds(previous).ToHashSet(), restricted.Enabled, restricted.IntimateEnabled);
        switch (refusal)
        {
            case AttributeRefusal.None: break;
            case AttributeRefusal.Unknown or AttributeRefusal.Unavailable:
                return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownProfileDetail, "That profile detail isn't available.");
            case AttributeRefusal.ContactDetails:
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.ProfileTextContact, "Remove phone numbers, email addresses, links and handles, then try again.");
            case AttributeRefusal.InvalidModes:
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidProfileDetail, "Choose where to show it from the modes this detail can appear in.");
            default: return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidProfileDetail, "Choose one of the options for this detail.");
        }
        // D464 (#450): at most three prompts answered; changing an answer you already have is always fine.
        if (existing is null && definition!.Category == "prompts")
        {
            var prompts = ProfileAttributes.All.Where(a => a.Category == "prompts").Select(a => a.Id).ToList();
            if (await db.ProfileAttributeValues.CountAsync(v => v.AccountId == me && prompts.Contains(v.AttributeId), token) >= ProfileAttributes.MaxPrompts)
                return Problem(StatusCodes.Status409Conflict, ProblemCodes.ProfilePromptLimit, $"Answer up to {ProfileAttributes.MaxPrompts} prompts. Remove one to answer another.");
        }
        if (definition!.Restricted)
        {
            if (!restricted.Sealable) return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.NotAvailable, "That detail can't be saved right now. Try again later.");
            // D473 (notice 0.23): express consent before the first save of a sensitive identity detail, and every later one.
            // Part 2: an intimate detail needs the separate intimate consent.
            if (RestrictedDetailConsents.CategoryOf(definition) is { } category && await RestrictedDetailEndpoints.ActiveAsync(db, me, token, category) is null)
                return Problem(StatusCodes.Status409Conflict, ProblemCodes.ConsentRequired, definition.Intimate
                    ? "Agree to adding intimate details first." : "Agree to adding identity and background details first.");
            // D473 part 2 (#663 §2): ID Verified now (D480) to add, change or publish an intimate detail (DEFAULT: adding
            // too, so nothing is collected that couldn't be shown). Removing one or withdrawing consent never needs it.
            if (definition.Intimate && (await db.MemberProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.AccountId == me, token) is not { } self || !IntimateDetailPolicy.IdVerified(self)))
                return Problem(StatusCodes.Status403Forbidden, ProblemCodes.IdVerificationRequired, "Only ID Verified members can add intimate details.");
            // Private by default: the first save is never published, whatever was asked; publishing is its own choice.
            // Part 2: an intimate detail also starts connections only.
            if (existing is null) modes = [];
        }
        var (modesBefore, connectionsOnlyBefore) = (existing?.Modes.ToList() ?? [], existing?.ConnectionsOnly ?? false);
        if (existing is null)
            db.ProfileAttributeValues.Add(existing = new ProfileAttributeValue { AccountId = me, AttributeId = id });
        // D463: changed free text is screened like About me, in the same transaction (TextHarmQueue); publishing only isn't.
        if (definition.Kind == AttributeKind.Text && previous != canonical)
            existing.TextRevision = screening().Enqueue(me, TextHarmSource.ProfileDetail, ProfileAttributes.TextSourceId(me, id), null, ProfileAttributes.TextOf(canonical), now);
        // D473: a restricted value is sealed; its plain column holds only the JSON null.
        (existing.Value, existing.SealedValue) = definition.Restricted ? ("null", restricted.Seal(me, id, canonical)) : (canonical, null);
        (existing.Modes, existing.CatalogueVersion, existing.UpdatedAt) = (modes, ProfileAttributes.Version, now);
        // D473 part 2: connections only (intimate details only); on from the first save, then as the member chooses.
        existing.ConnectionsOnly = definition.Intimate && (previous is null || (request.ConnectionsOnly ?? existing.ConnectionsOnly));
        Audit.Record(db, now, me, "account", "profile.detail.saved", "profile-detail", id);
        // PR 912 review (D542): a restricted value never enters profile versions, so its published change stamps here.
        await RestrictedChangedAsync(db, me, restricted, definition, modesBefore, modes,
            previous != canonical || existing.ConnectionsOnly != connectionsOnlyBefore, now, token);
        await db.SaveChangesAsync(token);
        await ProfilePrivacy.CaptureAsync(db, me, now, ProfileChangeOrigin.Member, token);
        return Results.Ok(await MineAsync(db, me, token, restricted));
    }

    /// <summary>
    /// PR 912 review (D542): restricted details (identity and background, income, intimate) are sealed and never in profile
    /// versions, so CaptureAsync can't see their changes. A member's change stamps their private
    /// <see cref="MemberProfile.PublicContentUpdatedAt"/> here (and settles reminders) only when what viewers see changes:
    /// the release flag on (the intimate flag and ID Verified now for an intimate detail), and, over the member's enabled,
    /// visible modes, either the shown modes differ before and after, or the value or its audience changed while it shows
    /// in one (round 5: adding or removing only a hidden mode is no update). A removal has no modes after. Viewers' bands come
    /// from profile versions and so never reflect it, which never reveals when a restricted detail changed. Returns whether it
    /// stamped. Unsaved.
    /// </summary>
    internal static async Task<bool> RestrictedChangedAsync(SwoovrDbContext db, Guid me, RestrictedDetails? restricted, AttributeDefinition? definition,
        IReadOnlyCollection<string> before, IReadOnlyCollection<string> after, bool contentChanged, DateTimeOffset now, CancellationToken token)
    {
        if (definition is not { Restricted: true } || before.Count == 0 && after.Count == 0) return false;
        if (await db.MemberProfiles.FindAsync([me], token) is not { Bot: false } profile) return false;
        // PR 912 review round 3: flag off, saved values are hidden from everyone (null: the caller can't tell, so it counts).
        if (restricted is not null && (!restricted.Enabled || definition.Intimate && (!restricted.IntimateEnabled || !IntimateDetailPolicy.IdVerified(profile)))) return false;
        var visible = (await db.MemberModes.Where(m => m.AccountId == me && m.Enabled && m.Visible).Select(m => m.ModeId).ToListAsync(token)).ToHashSet();
        var (shownBefore, shownAfter) = (before.Where(visible.Contains).ToHashSet(), after.Where(visible.Contains).ToHashSet());
        if (!shownBefore.SetEquals(shownAfter) || contentChanged && shownBefore.Count > 0)
        {
            await ProfilePrivacy.StampAsync(db, profile, now, token);
            return true;
        }
        return false;
    }

    /// <summary>
    /// The catalogue members can use now. D473: restricted details only while the flag is on; part 2: intimate details only
    /// while the intimate flag is on, the same for every member (nothing is inferred from gender or anything else).
    /// </summary>
    public static ProfileDetailCatalogue Catalogue(bool restrictedEnabled = false, bool intimateEnabled = false) => new(ProfileAttributes.Version,
        ProfileAttributes.Categories.Where(c => ProfileAttributes.All.Any(a => a.Category == c.Id && a.AvailableWith(restrictedEnabled, intimateEnabled))).Select(c => new ProfileDetailCategory(c.Id, c.Label)).ToList(),
        ProfileAttributes.All.Where(a => a.AvailableWith(restrictedEnabled, intimateEnabled)).Select(a => new ProfileDetailDefinition(a.Id, a.Category, a.Label, a.Kind.ToString().ToLowerInvariant(),
            a.Options.Where(o => !o.Deprecated).Select(o => new ProfileDetailOption(o.Id, o.Label)).ToList(), a.Modes, a.MaxChoices, a.Min, a.Max, a.Unit, a.Filterable,
            a.Restriction switch { DetailRestriction.SensitiveIdentity => "sensitive-identity", DetailRestriction.Income => "income", DetailRestriction.Intimate => "intimate", _ => null },
            a.Help)).ToList());
    // D463: for a "text" detail, Max is its length in characters.

    /// <summary>
    /// The member's own saved details (only ones still in the catalogue and available). D473: restricted ones opened, only
    /// while the flag is on; a single answer saved before a detail took several reads as a list of one.
    /// </summary>
    public static async Task<List<ProfileDetailValue>> MineAsync(SwoovrDbContext db, Guid me, CancellationToken cancellationToken, RestrictedDetails? restricted = null) =>
        (await db.ProfileAttributeValues.AsNoTracking().Where(v => v.AccountId == me).ToListAsync(cancellationToken))
            .Select(v => (Value: v, Definition: ProfileAttributes.Find(v.AttributeId)))
            .Where(x => x.Definition?.AvailableWith(restricted?.Enabled == true, restricted?.IntimateEnabled == true) == true)
            .Select(x => (x.Value, x.Definition, Json: x.Value.SealedValue is null ? x.Value.Value : restricted!.Open(x.Value)))
            .Where(x => x.Json is not null)
            .Select(x => new ProfileDetailValue(x.Value.AttributeId, JsonDocument.Parse(ProfileAttributes.Normalised(x.Definition!, x.Json!)).RootElement.Clone(), x.Value.Modes,
                x.Definition!.Intimate && x.Value.ConnectionsOnly)).ToList();

    /// <summary>
    /// What a viewer reads of a member's details in each shown mode: only details published in that mode, grouped by
    /// category in catalogue order. One query for the member, whatever the number of modes.
    /// </summary>
    /// <remarks>
    /// D473: a restricted detail is included only with <paramref name="restricted"/> enabled, when it's published in that
    /// mode; the caller has already decided the viewer may see the profile in it (blocks, reach and mode rules).
    /// D473 part 2: an intimate detail is included only with the intimate flag on and an <paramref name="intimate"/> audience
    /// the caller decided (IntimateDetailPolicy.Audience); without one (every caller but the eligible profile view) none is
    /// ever opened or sent.
    /// </remarks>
    public static async Task<Dictionary<string, IReadOnlyList<ProfileDetailView>>> PublishedAsync(SwoovrDbContext db, Guid account, IReadOnlyCollection<string> modes,
        CancellationToken cancellationToken, string? units = null, RestrictedDetails? restricted = null, IntimateAudience? intimate = null)
    {
        var values = await db.ProfileAttributeValues.AsNoTracking().Where(v => v.AccountId == account && v.Modes.Count > 0).ToListAsync(cancellationToken);
        var enabled = restricted?.Enabled == true;
        var audience = restricted?.IntimateEnabled == true ? intimate : null;
        bool Opens(ProfileAttributeValue v) => ProfileAttributes.Find(v.AttributeId) is { } d && (d.Intimate ? audience is not null : enabled);
        var opened = values.Where(v => v.SealedValue is not null && Opens(v)).ToDictionary(v => v.AttributeId, v => restricted!.Open(v));
        var order = ProfileAttributes.All.Select((a, i) => (a.Id, i)).ToDictionary(x => x.Id, x => x.i);
        IReadOnlyList<string>? Labels(ProfileAttributeValue v, string m) => v.SealedValue is null ? ProfileAttributes.Shown(v, m, units)
            : ProfileAttributes.Find(v.AttributeId) is { Intimate: true } ? ProfileAttributes.ShownIntimate(v, opened.GetValueOrDefault(v.AttributeId), m, audience, units)
            : ProfileAttributes.ShownRestricted(v, opened.GetValueOrDefault(v.AttributeId), m, enabled, units);
        return modes.ToDictionary(m => m, m => (IReadOnlyList<ProfileDetailView>)values
            .Select(v => (Value: v, Labels: Labels(v, m))).Where(x => x.Labels is not null)
            .OrderBy(x => order.GetValueOrDefault(x.Value.AttributeId, int.MaxValue))
            .Select(x => { var d = ProfileAttributes.Find(x.Value.AttributeId)!; return new ProfileDetailView(d.Id, d.Category, d.Label, x.Labels!, ProfileAttributes.Categories.First(c => c.Id == d.Category).Label); }).ToList());
    }
}
