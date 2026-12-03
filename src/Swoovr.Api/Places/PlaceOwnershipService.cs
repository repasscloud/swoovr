using Microsoft.EntityFrameworkCore;
using Npgsql;
using Swoovr.Api.Accounts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Places;

public enum PlaceOwnershipOutcome { Done, NotFound, OrganisationNotFound, OwnerChanged, AlreadyOwner, NameTaken, Invalid, Denied, AlreadyRequested, NotPending }

/// <summary>D531: what an ownership change did. Problem is the reason for Invalid; Claim is the claim made or changed.</summary>
public sealed record PlaceOwnershipResult(PlaceOwnershipOutcome Outcome, PlaceClaim? Claim = null, string? Problem = null)
{
    public bool Ok => Outcome == PlaceOwnershipOutcome.Done;
}

/// <summary>
/// D531 (issue 826, epic 820): who owns a Swoovr place. The one place where ownership changes, for staff today and the
/// partner portal later (issue 827). The service does no role checks of its own: callers authorise first.
/// <list type="bullet">
/// <item>Staff (Admin › Places): the endpoint checks Admin (MFA elevation applies to every admin write, D366); Support reads.
/// <see cref="AssignAsync"/> assigns or transfers, <see cref="RevokeAsync"/> ends ownership, <see cref="ApproveAsync"/> and
/// <see cref="RejectAsync"/> decide a pending claim. Each needs the owner the caller saw (<c>expectedOwnerId</c>), so a
/// change made meanwhile is refused instead of overwritten.</item>
/// <item>Partner portal (issue 827, not built): an endpoint resolves the venues-realm session, builds a
/// <see cref="PlacePartnerScope"/> with <see cref="PlacePartnerScope.ForSession"/> and calls the <c>Partner…</c> methods
/// here. They refuse any organisation outside the scope (tenant isolation) and can only request a claim, never approve
/// one. Staff privileges are never used for partner calls.</item>
/// </list>
/// Only an approved claim sets ownership; nothing here infers it from a Google listing, an email address or domain, or an
/// import. Every change is audited with ids only (no names or references) and runs in one transaction that locks the
/// place row; the partial unique index <c>ix_place_claims_one_owner</c> is the last guard against a concurrent second owner.
/// </summary>
public sealed class PlaceOwnershipService(SwoovrDbContext db)
{
    // ---- Staff ----

    /// <summary>
    /// Makes an organisation the place's owner with an approved claim. Give an existing organisation's id or a new
    /// organisation's name (created here). <paramref name="expectedOwnerId"/> is the owner the caller saw: null to assign an
    /// unclaimed place, the current owner to transfer it (its claim is revoked as "transferred").
    /// </summary>
    public async Task<PlaceOwnershipResult> AssignAsync(Guid placeId, Guid? organisationId, string? newOrganisationName, string? reference, Guid? expectedOwnerId,
        Guid actor, DateTimeOffset now, CancellationToken token)
    {
        if (PlaceOwnershipPolicy.ReferenceProblem(reference) is { } bad) return new(PlaceOwnershipOutcome.Invalid, Problem: bad);
        var named = SwoovrPlacePolicy.Clean(newOrganisationName) is not null;
        if (organisationId.HasValue == named)
            return new(PlaceOwnershipOutcome.Invalid, Problem: "Choose an organisation, or give a new organisation's name.");
        if (organisationId is null && PlaceOwnershipPolicy.NameProblem(newOrganisationName) is { } badName) return new(PlaceOwnershipOutcome.Invalid, Problem: badName);
        return await InTransactionAsync(placeId, token, async place =>
        {
            if (place.ClaimedByVenueId != expectedOwnerId) return new(PlaceOwnershipOutcome.OwnerChanged);
            VenueOrganisation organisation;
            if (organisationId is { } id)
            {
                if (await db.VenueOrganisations.SingleOrDefaultAsync(o => o.Id == id, token) is not { } existing) return new(PlaceOwnershipOutcome.OrganisationNotFound);
                organisation = existing;
            }
            else
            {
                var name = SwoovrPlacePolicy.Clean(newOrganisationName)!;
                var key = PlaceNames.Key(name);
                if (await db.VenueOrganisations.AnyAsync(o => o.NameKey == key, token)) return new(PlaceOwnershipOutcome.NameTaken);
                organisation = new VenueOrganisation { Id = Guid.NewGuid(), Name = name, NameKey = key, CreatedAt = now, CreatedBy = actor };
                db.VenueOrganisations.Add(organisation);
                Audit.Record(db, now, actor, "account", "venue-organisation.created", "venue-organisation", organisation.Id.ToString());
            }
            if (place.ClaimedByVenueId == organisation.Id) return new(PlaceOwnershipOutcome.AlreadyOwner);
            var previous = await EndCurrentAsync(place, actor, now, PlaceOwnershipPolicy.Transferred, token);
            // A pending claim by the new owner is settled by this approval.
            var claim = await db.PlaceClaims.SingleOrDefaultAsync(c => c.PlaceId == place.Id && c.OrganisationId == organisation.Id && c.Status == PlaceClaimStatus.Pending, token);
            if (claim is null)
            {
                claim = new PlaceClaim { Id = Guid.NewGuid(), PlaceId = place.Id, OrganisationId = organisation.Id, RequestedAt = now, RequestedBy = actor };
                db.PlaceClaims.Add(claim);
            }
            Approve(place, claim, reference!, actor, now);
            Audit.Record(db, now, actor, "account", previous is null ? "swoovr-place.owner-assigned" : "swoovr-place.owner-transferred", "swoovr-place", place.Id.ToString(),
                previous is null ? $"organisation={organisation.Id};claim={claim.Id}" : $"from={previous.OrganisationId};to={organisation.Id};claim={claim.Id}");
            return new(PlaceOwnershipOutcome.Done, claim);
        });
    }

    /// <summary>Ends the current owner's approved claim; the place is unclaimed again (listed, or still retired).</summary>
    public Task<PlaceOwnershipResult> RevokeAsync(Guid placeId, Guid expectedOwnerId, Guid actor, DateTimeOffset now, CancellationToken token) =>
        InTransactionAsync(placeId, token, async place =>
        {
            if (place.ClaimedByVenueId is null || place.ClaimedByVenueId != expectedOwnerId) return new(PlaceOwnershipOutcome.OwnerChanged);
            var ended = await EndCurrentAsync(place, actor, now, PlaceOwnershipPolicy.Revoked, token);
            Audit.Record(db, now, actor, "account", "swoovr-place.owner-revoked", "swoovr-place", place.Id.ToString(),
                $"organisation={expectedOwnerId};claim={ended?.Id}");
            return new(PlaceOwnershipOutcome.Done, ended);
        });

    /// <summary>
    /// Approves a pending claim after staff verified the business. Refused when the place already has an owner: transfer it
    /// with <see cref="AssignAsync"/> instead, so an existing owner is never replaced by accident.
    /// </summary>
    public async Task<PlaceOwnershipResult> ApproveAsync(Guid claimId, string? reference, Guid actor, DateTimeOffset now, CancellationToken token)
    {
        if (PlaceOwnershipPolicy.ReferenceProblem(reference) is { } bad) return new(PlaceOwnershipOutcome.Invalid, Problem: bad);
        if (await db.PlaceClaims.AsNoTracking().Where(c => c.Id == claimId).Select(c => (Guid?)c.PlaceId).SingleOrDefaultAsync(token) is not { } placeId)
            return new(PlaceOwnershipOutcome.NotFound);
        return await InTransactionAsync(placeId, token, async place =>
        {
            var claim = await db.PlaceClaims.SingleAsync(c => c.Id == claimId, token);
            if (claim.Status != PlaceClaimStatus.Pending) return new(PlaceOwnershipOutcome.NotPending, claim);
            if (place.ClaimedByVenueId is not null) return new(PlaceOwnershipOutcome.OwnerChanged, claim);
            Approve(place, claim, reference!, actor, now);
            Audit.Record(db, now, actor, "account", "swoovr-place.claim-approved", "swoovr-place", place.Id.ToString(), $"organisation={claim.OrganisationId};claim={claim.Id}");
            return new(PlaceOwnershipOutcome.Done, claim);
        });
    }

    /// <summary>Refuses a pending claim; nothing about the place changes.</summary>
    public async Task<PlaceOwnershipResult> RejectAsync(Guid claimId, Guid actor, DateTimeOffset now, CancellationToken token)
    {
        if (await db.PlaceClaims.AsNoTracking().Where(c => c.Id == claimId).Select(c => (Guid?)c.PlaceId).SingleOrDefaultAsync(token) is not { } placeId)
            return new(PlaceOwnershipOutcome.NotFound);
        return await InTransactionAsync(placeId, token, async place =>
        {
            var claim = await db.PlaceClaims.SingleAsync(c => c.Id == claimId, token);
            if (claim.Status != PlaceClaimStatus.Pending) return new(PlaceOwnershipOutcome.NotPending, claim);
            (claim.Status, claim.DecidedAt, claim.DecidedBy) = (PlaceClaimStatus.Rejected, now, actor);
            Audit.Record(db, now, actor, "account", "swoovr-place.claim-rejected", "swoovr-place", place.Id.ToString(), $"organisation={claim.OrganisationId};claim={claim.Id}");
            return new(PlaceOwnershipOutcome.Done, claim);
        });
    }

    /// <summary>
    /// Retires or restores a place under the same row lock as ownership changes (PR 882 review), so a restore that races an
    /// assignment or revocation still lists it as claimed exactly when it has an owner. Status is written only here and by
    /// the ownership changes above; a place edit never writes it. Audited as before (swoovr-place.retired / .restored).
    /// </summary>
    public Task<PlaceOwnershipResult> RetireAsync(Guid placeId, bool retire, Guid actor, DateTimeOffset now, CancellationToken token) =>
        InTransactionAsync(placeId, token, place =>
        {
            var next = retire ? SwoovrPlaceStatus.Retired : place.ClaimedByVenueId is null ? SwoovrPlaceStatus.Listed : SwoovrPlaceStatus.Claimed;
            if (place.Status != next)
            {
                (place.Status, place.UpdatedBy, place.UpdatedAt) = (next, actor, now);
                Audit.Record(db, now, actor, "account", retire ? "swoovr-place.retired" : "swoovr-place.restored", "swoovr-place", place.Id.ToString());
            }
            return Task.FromResult(new PlaceOwnershipResult(PlaceOwnershipOutcome.Done));
        });

    // ---- Partner portal (issue 827): organisation-scoped, never staff privileges ----

    /// <summary>
    /// Extension point for issue 827: a verified partner asks to own a place for one of its organisations. It stays pending
    /// (no ownership) until an Admin approves it with evidence. Refused outside the scope (tenant isolation).
    /// </summary>
    public async Task<PlaceOwnershipResult> PartnerRequestAsync(PlacePartnerScope scope, Guid organisationId, Guid placeId, DateTimeOffset now, CancellationToken token)
    {
        if (!scope.Covers(organisationId)) return new(PlaceOwnershipOutcome.Denied);
        if (!await db.VenueOrganisations.AnyAsync(o => o.Id == organisationId, token)) return new(PlaceOwnershipOutcome.OrganisationNotFound);
        return await InTransactionAsync(placeId, token, async place =>
        {
            if (place.Status == SwoovrPlaceStatus.Retired) return new(PlaceOwnershipOutcome.NotFound);
            if (place.ClaimedByVenueId == organisationId) return new(PlaceOwnershipOutcome.AlreadyOwner);
            if (await db.PlaceClaims.AnyAsync(c => c.PlaceId == place.Id && c.OrganisationId == organisationId && c.Status == PlaceClaimStatus.Pending, token))
                return new(PlaceOwnershipOutcome.AlreadyRequested);
            var claim = new PlaceClaim { Id = Guid.NewGuid(), PlaceId = place.Id, OrganisationId = organisationId, Status = PlaceClaimStatus.Pending, RequestedAt = now, RequestedBy = scope.AccountId };
            db.PlaceClaims.Add(claim);
            Audit.Record(db, now, scope.AccountId, "account", "swoovr-place.claim-requested", "swoovr-place", place.Id.ToString(), $"organisation={organisationId};claim={claim.Id}");
            return new(PlaceOwnershipOutcome.Done, claim);
        });
    }

    /// <summary>Extension point for issue 827: the places one organisation owns (any number of locations), or null outside the scope.</summary>
    public async Task<IReadOnlyList<SwoovrPlace>?> PartnerPlacesAsync(PlacePartnerScope scope, Guid organisationId, CancellationToken token) =>
        !scope.Covers(organisationId) ? null
            : await db.SwoovrPlaces.AsNoTracking().Where(p => p.ClaimedByVenueId == organisationId).OrderBy(p => p.NameKey).ThenBy(p => p.Id).ToListAsync(token);

    /// <summary>
    /// Extension point for issue 827: one place a partner may manage, only when an organisation in its scope owns it now.
    /// Null for anything else (another tenant's place, an unclaimed one, or a revoked owner), so callers answer 404.
    /// </summary>
    public async Task<SwoovrPlace?> PartnerPlaceAsync(PlacePartnerScope scope, Guid placeId, CancellationToken token) =>
        await db.SwoovrPlaces.AsNoTracking().SingleOrDefaultAsync(p => p.Id == placeId, token) is { ClaimedByVenueId: { } owner } place && scope.Covers(owner) ? place : null;

    // ---- Shared ----

    private static void Approve(SwoovrPlace place, PlaceClaim claim, string reference, Guid actor, DateTimeOffset now)
    {
        (claim.Status, claim.DecidedAt, claim.DecidedBy, claim.Reference) = (PlaceClaimStatus.Approved, now, actor, SwoovrPlacePolicy.Clean(reference));
        place.ClaimedByVenueId = claim.OrganisationId;
        if (place.Status == SwoovrPlaceStatus.Listed) place.Status = SwoovrPlaceStatus.Claimed;
        (place.UpdatedBy, place.UpdatedAt) = (actor, now);
    }

    /// <summary>Ends the place's approved claim (if any) and clears the owner; the place is listed again unless retired.</summary>
    private async Task<PlaceClaim?> EndCurrentAsync(SwoovrPlace place, Guid actor, DateTimeOffset now, string reason, CancellationToken token)
    {
        var current = await db.PlaceClaims.SingleOrDefaultAsync(c => c.PlaceId == place.Id && c.Status == PlaceClaimStatus.Approved, token);
        if (current is not null) (current.Status, current.EndedAt, current.EndedBy, current.EndReason) = (PlaceClaimStatus.Revoked, now, actor, reason);
        place.ClaimedByVenueId = null;
        if (place.Status == SwoovrPlaceStatus.Claimed) place.Status = SwoovrPlaceStatus.Listed;
        (place.UpdatedBy, place.UpdatedAt) = (actor, now);
        // The ended claim is saved before the next one is approved, so the one-owner index never sees two at once.
        await db.SaveChangesAsync(token);
        return current;
    }

    /// <summary>
    /// Runs one change with the place row locked (FOR UPDATE), so a concurrent change waits and then sees the new owner.
    /// A unique violation (a second approved claim, a second pending claim, a twin organisation name) is a conflict.
    /// </summary>
    private async Task<PlaceOwnershipResult> InTransactionAsync(Guid placeId, CancellationToken token, Func<SwoovrPlace, Task<PlaceOwnershipResult>> change)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM swoovr_places WHERE id = {placeId} FOR UPDATE", token);
            var place = await db.SwoovrPlaces.SingleOrDefaultAsync(p => p.Id == placeId, token);
            if (place is null) return new(PlaceOwnershipOutcome.NotFound);
            // Read what another transaction committed while this one waited for the lock.
            await db.Entry(place).ReloadAsync(token);
            var result = await change(place);
            if (!result.Ok) { await transaction.RollbackAsync(token); db.ChangeTracker.Clear(); return result; }
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return result;
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } unique)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            return new(unique.ConstraintName switch
            {
                "ix_place_claims_one_pending" => PlaceOwnershipOutcome.AlreadyRequested,
                "ix_venue_organisations_name_key" => PlaceOwnershipOutcome.NameTaken,
                _ => PlaceOwnershipOutcome.OwnerChanged,
            });
        }
    }
}
