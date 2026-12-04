using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Api.Evidence;
using Swoovr.Api.Retention;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Profiles;

/// <summary>
/// D473 (#663 part 1, notice 0.23): the release flag and the encryption of restricted profile details (sensitive identity and
/// background, income). Off (`Profiles:RestrictedDetails:Enabled`, default false; HostingPolicy refuses it in production
/// before notice 0.23 is in force) they aren't in the catalogue, can't be saved and are shown to nobody, exactly as the
/// D457 §5 gate; saved values are kept until the member removes them, withdraws consent or deletes the account. Values are
/// sealed with the identity store keys (RestrictedDetailSeal) and never logged, audited or sent to analytics.
/// </summary>
public sealed class RestrictedDetails(bool enabled, IReadOnlyDictionary<byte, byte[]> keys, bool intimateEnabled = false)
{
    public const string Switch = "Profiles:RestrictedDetails:Enabled";
    /// <summary>
    /// D473 part 2 (#663 §2): intimate details have their own release flag (default false; on in local and UAT; HostingPolicy
    /// refuses it outside UAT before notice 0.23 is in force). Sealing, consent records and staff access are shared.
    /// </summary>
    public const string IntimateSwitch = "Profiles:IntimateDetails:Enabled";
    public bool Enabled { get; } = enabled;
    public bool IntimateEnabled { get; } = intimateEnabled;
    /// <summary>Whether a value can be sealed here (an identity store key is configured).</summary>
    public bool Sealable => keys.Count > 0;

    public static RestrictedDetails From(IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        return new(configuration.GetValue<bool>(Switch), services.GetRequiredService<Verification.IdentityKeys>().Encryption, configuration.GetValue<bool>(IntimateSwitch));
    }

    public byte[] Seal(Guid account, string detail, string canonicalJson)
    {
        var version = keys.Keys.Max();
        return RestrictedDetailSeal.Seal(account, detail, canonicalJson, version, keys[version]);
    }

    /// <summary>A restricted value's canonical JSON, or null when it isn't sealed or can't be opened.</summary>
    public string? Open(ProfileAttributeValue value) => value.SealedValue is null ? null : RestrictedDetailSeal.Open(value.AccountId, value.AttributeId, keys, value.SealedValue);

    /// <summary>The value's canonical JSON whether sealed or not (null for a sealed value that can't be opened).</summary>
    public string? Read(ProfileAttributeValue value) => value.SealedValue is null ? value.Value : Open(value);
}

/// <summary>
/// D473 (#663 §3, notice 0.23): consent to sensitive identity and background details, its withdrawal, staff opening them
/// with a recorded reason, and the 24-month limit on the consent records.
/// </summary>
public static class RestrictedDetailEndpoints
{
    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapGet("/me/restricted-details", async (ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            return Results.Ok(await StateAsync(accounts.Db!, RestrictedDetails.From(accounts.Services), current!.Profile!.AccountId, cancellationToken));
        });
        // Consent is given in its own dialog, with an unticked box: Agree must be true. Never inferred from the notice acknowledgement.
        api.MapPut("/me/restricted-details/consent", async (RestrictedConsentRequest? request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var restricted = RestrictedDetails.From(accounts.Services);
            if (!restricted.Enabled) return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownProfileDetail, "Those profile details aren't available.");
            if (request?.Agree != true) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Tick the box to agree, or choose Not now.");
            var (db, me) = (accounts.Db!, current!.Profile!.AccountId);
            await GrantAsync(db, me, clock.GetUtcNow(), cancellationToken);
            return Results.Ok(await StateAsync(db, restricted, me, cancellationToken));
        });
        // Withdrawal always works, flag on or off, and removes every sensitive identity detail at once.
        api.MapDelete("/me/restricted-details/consent", async (ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (db, me) = (accounts.Db!, current!.Profile!.AccountId);
            await WithdrawAsync(db, me, clock.GetUtcNow(), cancellationToken, restricted: RestrictedDetails.From(accounts.Services));
            return Results.Ok(await StateAsync(db, RestrictedDetails.From(accounts.Services), me, cancellationToken));
        });

        // Staff (notice 0.23): never routine browsing. Trust & Safety, Legal or an admin, a live restricted-details-open
        // grant, a recorded purpose and no conflict of interest; the access is recorded (identity_accesses, audit and the
        // sensitive-access log) with ids only.
        app.MapPost("/api/admin/accounts/{id:guid}/restricted-details", async (Guid id, RestrictedDetailsRequest? request, ClaimsPrincipal user, AccountResolver accounts,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var current = await accounts.ResolveAsync(user, cancellationToken);
            if (current is null) return Results.Unauthorized();
            if (current.Account is null || accounts.Db is null) return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.PersistenceUnavailable, "Accounts are unavailable.");
            if (current.Facts.Realm != AccountRealm.Staff || !StaffAccessPolicy.MayOpenRestrictedDetails(current.Allows)) return Results.Forbid();
            // D473 (PR 706 review): flag off, saved values are hidden from everyone, staff included (only the member's export
            // keeps them). Refused before anything is recorded as opened.
            var restricted = RestrictedDetails.From(accounts.Services);
            if (!restricted.Enabled) return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownProfileDetail, "Restricted details are switched off.");
            var db = accounts.Db;
            if (await StaffAccessEndpoints.ExcludedAsync(db, current.Account.Id, [id], cancellationToken)) return StaffAccessEndpoints.Conflict();
            var purpose = request?.Purpose?.Trim();
            if (string.IsNullOrEmpty(purpose) || purpose.Length > VerifiedIdentityPolicy.PurposeMax) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PurposeRequired, "Record a purpose (up to 500 characters).");
            var now = clock.GetUtcNow();
            if (await StaffAccessEndpoints.GrantAsync(db, current.Account.Id, StaffAccessPolicy.RestrictedDetailsOpen, now, cancellationToken) is null)
                return StaffAccessEndpoints.NeedsGrant(StaffAccessPolicy.RestrictedDetailsOpen);
            if (!await db.Accounts.AnyAsync(a => a.Id == id && a.Realm == AccountRealm.Members, cancellationToken)) return Results.NotFound();
            db.IdentityAccesses.Add(new IdentityAccess { AccountId = id, ActorAccountId = current.Account.Id, Purpose = purpose, ReasonCode = "restricted-details", At = now });
            Audit.Record(db, now, current.Account.Id, "account", "restricted-details.opened", "account", id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(await StaffViewAsync(db, restricted, id, cancellationToken));
        }).RequireAuthorization();
    }

    public static async Task<RestrictedDetailState> StateAsync(SwoovrDbContext db, RestrictedDetails restricted, Guid account, CancellationToken cancellationToken)
    {
        var consent = await ActiveAsync(db, account, cancellationToken);
        return new(restricted.Enabled, consent is not null, consent?.GrantedAt, consent?.NoticeVersion);
    }

    /// <summary>The member's active consent in one scope (part 2: sensitive identity by default, or intimate).</summary>
    public static Task<RestrictedDetailConsent?> ActiveAsync(SwoovrDbContext db, Guid account, CancellationToken cancellationToken, string category = RestrictedDetailConsents.SensitiveIdentity) =>
        db.RestrictedDetailConsents.AsNoTracking().SingleOrDefaultAsync(c => c.AccountId == account && c.Category == category && c.WithdrawnAt == null, cancellationToken);

    /// <summary>Records consent once (a second agreement keeps the first), under the member's lifecycle lease. Part 2: per scope.</summary>
    public static async Task GrantAsync(SwoovrDbContext db, Guid account, DateTimeOffset now, CancellationToken cancellationToken, string category = RestrictedDetailConsents.SensitiveIdentity)
    {
        await using var lease = await AccountLifecycleLease.AcquireAsync(db, account, cancellationToken);
        if (await ActiveAsync(db, account, cancellationToken, category) is not null) return;
        db.RestrictedDetailConsents.Add(new RestrictedDetailConsent { Id = Guid.NewGuid(), AccountId = account, Category = category,
            GrantedAt = now, NoticeVersion = PrivacyNoticeVersion.Current });
        Audit.Record(db, now, account, "account", category == RestrictedDetailConsents.Intimate ? "profile.intimate-consent.granted" : "profile.restricted-consent.granted", "account", account.ToString());
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Withdrawal (notice 0.23: "as easy as giving consent"): every sensitive identity detail is deleted at once (its text
    /// screening goes stale), the consent is marked withdrawn, and a new profile version is captured. Under the member's
    /// lifecycle lease, so a save racing it can't put a detail back without consent.
    /// </summary>
    /// <remarks>Part 2: per scope. Withdrawing intimate consent removes every intimate detail and leaves identity ones alone, and the reverse.</remarks>
    public static async Task WithdrawAsync(SwoovrDbContext db, Guid account, DateTimeOffset now, CancellationToken cancellationToken, string category = RestrictedDetailConsents.SensitiveIdentity,
        RestrictedDetails? restricted = null)
    {
        await using var lease = await AccountLifecycleLease.AcquireAsync(db, account, cancellationToken);
        var covered = RestrictedDetailConsents.Covered(category);
        // PR 912 review round 3 (D542): the published details this removes, read first (ids and modes only, never values).
        var published = await db.ProfileAttributeValues.AsNoTracking().Where(v => v.AccountId == account && covered.Contains(v.AttributeId) && v.Modes.Count > 0)
            .Select(v => new { v.AttributeId, v.Modes }).ToListAsync(cancellationToken);
        var removed = await db.ProfileAttributeValues.Where(v => v.AccountId == account && covered.Contains(v.AttributeId)).ExecuteDeleteAsync(cancellationToken);
        var ended = await db.RestrictedDetailConsents.Where(c => c.AccountId == account && c.Category == category && c.WithdrawnAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.WithdrawnAt, now).SetProperty(c => c.WithdrawnReason, RestrictedDetailConsents.Withdrawn), cancellationToken);
        if (removed == 0 && ended == 0) return;
        // Removing a published detail is the member's meaningful update (versions never hold restricted values).
        foreach (var detail in published)
            if (await ProfileAttributeEndpoints.RestrictedChangedAsync(db, account, restricted, ProfileAttributes.Find(detail.AttributeId), detail.Modes, [], true, now, cancellationToken)) break;
        Audit.Record(db, now, account, "account", category == RestrictedDetailConsents.Intimate ? "profile.intimate-consent.withdrawn" : "profile.restricted-consent.withdrawn", "account", account.ToString());
        await db.SaveChangesAsync(cancellationToken);
        await ProfilePrivacy.CaptureAsync(db, account, now, ProfileChangeOrigin.Member, cancellationToken);
    }

    /// <summary>Every restricted detail of a member, opened, for staff with a recorded reason (labels, never option ids).</summary>
    public static async Task<StaffRestrictedDetails> StaffViewAsync(SwoovrDbContext db, RestrictedDetails restricted, Guid account, CancellationToken cancellationToken)
    {
        // D473: nothing is opened while the release flag is off (the endpoint refuses first; this keeps any other caller to it).
        var ids = restricted.Enabled ? ProfileAttributes.All.Where(a => a.Restricted).Select(a => a.Id).ToList() : [];
        var rows = await db.ProfileAttributeValues.AsNoTracking().Where(v => v.AccountId == account && ids.Contains(v.AttributeId)).ToListAsync(cancellationToken);
        var details = rows.OrderBy(v => ids.IndexOf(v.AttributeId)).Select(v =>
        {
            var definition = ProfileAttributes.Find(v.AttributeId)!;
            var json = restricted.Read(v);
            var text = definition.Kind == AttributeKind.Text && json is not null ? ProfileAttributes.TextOf(json) : null;
            return new StaffRestrictedDetail(definition.Id, definition.Category, definition.Label,
                json is null ? ["(can't be opened with the configured keys)"] : ProfileAttributes.AllLabels(definition, ProfileAttributes.Normalised(definition, json)), v.Modes,
                text is null ? null : ContentRemovalPolicy.Hash(text), definition.Intimate ? v.ConnectionsOnly : null);
        }).ToList();
        var consent = await ActiveAsync(db, account, cancellationToken);
        var intimate = await ActiveAsync(db, account, cancellationToken, RestrictedDetailConsents.Intimate);
        return new(details, consent is not null, consent?.GrantedAt, intimate is not null, intimate?.GrantedAt);
    }
}

/// <summary>
/// D473 (notice 0.23): consent and withdrawal records are kept at most 24 months after withdrawal or account closure, then
/// deleted; a member under a legal hold keeps them while it lasts. An unknown hold status fails closed (nothing deleted).
/// </summary>
public sealed class RestrictedDetailRetention(SwoovrDbContext db, EvidencePreservation evidence, TimeProvider clock)
{
    public async Task<int?> PurgeAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var cutoff = now - RestrictedDetailConsents.RecordRetention;
        await using var authority = await PreservationLease.ExclusiveAsync(db, token);
        var due = await db.RestrictedDetailConsents.AsNoTracking().Where(c => c.WithdrawnAt != null && c.WithdrawnAt <= cutoff).Select(c => new { c.Id, c.AccountId }).ToListAsync(token);
        if (due.Count == 0) return 0;
        var held = await evidence.TryHeldAccountsAsync(token);
        if (held is null || await db.LegalHolds.AnyAsync(h => h.RelatedAccountIds == null, token)) return null;
        foreach (var related in await db.LegalHolds.Where(h => h.Status != LegalHoldStatus.Released).Select(h => h.RelatedAccountIds!).ToListAsync(token)) held.UnionWith(related);
        var ids = due.Where(d => !held.Contains(d.AccountId)).Select(d => d.Id).ToList();
        return ids.Count == 0 ? 0 : await db.RestrictedDetailConsents.Where(c => ids.Contains(c.Id) && c.WithdrawnAt != null && c.WithdrawnAt <= cutoff).ExecuteDeleteAsync(token);
    }
}
