using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Places;

/// <summary>
/// D531 (issue 826, epic 820): place ownership in Admin › Places. Support reads who owns a place and its claims; only Admin
/// assigns, transfers or revokes ownership and decides pending claims (every admin write needs MFA elevation, D366, applied
/// by MfaPrivilegedMiddleware). Support has no way to change ownership and nothing here raises its privileges. Business,
/// Legal and Trust &amp; Safety staff and members are refused, as on the rest of Admin › Places. No member route exists:
/// members only ever see "claimed" (the violet mark), never the owner.
/// The partner portal (issue 827) will add its own organisation-scoped routes that call <see cref="PlaceOwnershipService"/>'s
/// Partner… methods with a <see cref="PlacePartnerScope"/>; it must not reuse these staff routes.
/// </summary>
public static class PlaceOwnershipEndpoints
{
    public static void Map(WebApplication app)
    {
        var places = app.MapGroup("/api/admin/swoovr-places").RequireAuthorization();
        places.MapGet("/{id:guid}/ownership", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            return await db.SwoovrPlaces.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, token) is { } place
                ? Results.Ok(await ViewAsync(db, place, current!.Allows(AccountRole.Admin), token)) : Results.NotFound();
        });
        places.MapPut("/{id:guid}/owner", async (Guid id, SwoovrPlaceOwnerRequest? request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            if (request is null) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Choose an organisation and say how it was verified.");
            var db = accounts.Db!;
            var result = await new PlaceOwnershipService(db).AssignAsync(id, request.OrganisationId, request.NewOrganisation, request.Reference, request.ExpectedOwnerId,
                current!.Account!.Id, clock.GetUtcNow(), token);
            return await AnswerAsync(db, id, result, token);
        });
        places.MapPost("/{id:guid}/owner/revoke", async (Guid id, SwoovrPlaceOwnerRevokeRequest? request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            if (request?.ExpectedOwnerId is not { } expected) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Say which owner to remove.");
            var db = accounts.Db!;
            return await AnswerAsync(db, id, await new PlaceOwnershipService(db).RevokeAsync(id, expected, current!.Account!.Id, clock.GetUtcNow(), token), token);
        });

        var claims = app.MapGroup("/api/admin/place-claims").RequireAuthorization();
        claims.MapPost("/{id:guid}/{decision:regex(^(approve|reject)$)}", async (Guid id, string decision, SwoovrPlaceClaimDecision? request, ClaimsPrincipal user,
            AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var service = new PlaceOwnershipService(db);
            var (actor, now) = (current!.Account!.Id, clock.GetUtcNow());
            var result = decision == "approve" ? await service.ApproveAsync(id, request?.Reference, actor, now, token) : await service.RejectAsync(id, actor, now, token);
            return await AnswerAsync(db, result.Claim?.PlaceId ?? Guid.Empty, result, token);
        });

        // The organisations staff can choose from when assigning an owner (search by name), with how many places each owns.
        app.MapGet("/api/admin/venue-organisations", async (string? q, ClaimsPrincipal user, AccountResolver accounts, CancellationToken token) =>
        {
            var (_, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            var key = PlaceNames.Key(q ?? "");
            if (key.Length > PlaceOwnershipPolicy.OrganisationNameMax || key.Any(char.IsControl))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, $"Search with up to {PlaceOwnershipPolicy.OrganisationNameMax} letters.");
            var db = accounts.Db!;
            var rows = db.VenueOrganisations.AsNoTracking();
            if (key.Length > 0)
            {
                var escaped = "%" + key.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
                rows = rows.Where(o => EF.Functions.Like(o.NameKey, escaped, @"\"));
            }
            var list = await rows.OrderBy(o => o.NameKey).ThenBy(o => o.Id).Take(PlaceOwnershipPolicy.OrganisationListLimit)
                .Select(o => new VenueOrganisationView(o.Id, o.Name, db.SwoovrPlaces.Count(p => p.ClaimedByVenueId == o.Id))).ToListAsync(token);
            return Results.Ok(list);
        }).RequireAuthorization();
    }

    private static async Task<IResult> AnswerAsync(SwoovrDbContext db, Guid placeId, PlaceOwnershipResult result, CancellationToken token) => result.Outcome switch
    {
        PlaceOwnershipOutcome.Done => Results.Ok(await ViewAsync(db, await db.SwoovrPlaces.AsNoTracking().SingleAsync(p => p.Id == placeId, token), true, token)),
        PlaceOwnershipOutcome.Invalid => Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, result.Problem ?? "Check the ownership details."),
        PlaceOwnershipOutcome.NotFound => Results.NotFound(),
        PlaceOwnershipOutcome.OrganisationNotFound => Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "That organisation isn't in Swoovr. Choose it from the list."),
        PlaceOwnershipOutcome.NameTaken => Problem(StatusCodes.Status409Conflict, "organisation-exists", "An organisation with that name is already in Swoovr. Choose it from the list."),
        PlaceOwnershipOutcome.AlreadyOwner => Problem(StatusCodes.Status409Conflict, "already-owner", "That organisation already owns this place."),
        PlaceOwnershipOutcome.NotPending => Problem(StatusCodes.Status409Conflict, "claim-decided", "That claim has already been decided."),
        PlaceOwnershipOutcome.AlreadyRequested => Problem(StatusCodes.Status409Conflict, "claim-pending", "That organisation already has a claim waiting for this place."),
        _ => Problem(StatusCodes.Status409Conflict, "owner-changed", "Someone changed this place's owner meanwhile. Reload the page and check before trying again."),
    };

    /// <summary>The owner (approved claim) of each place, with the organisation's name and when it was approved.</summary>
    internal static async Task<Dictionary<Guid, SwoovrPlaceOwner>> OwnersAsync(SwoovrDbContext db, IReadOnlyList<SwoovrPlace> places, CancellationToken token)
    {
        var ids = places.Where(p => p.ClaimedByVenueId is not null).Select(p => p.Id).ToList();
        if (ids.Count == 0) return [];
        return await (from c in db.PlaceClaims.AsNoTracking()
                      join o in db.VenueOrganisations.AsNoTracking() on c.OrganisationId equals o.Id
                      where ids.Contains(c.PlaceId) && c.Status == PlaceClaimStatus.Approved
                      select new { c.PlaceId, Owner = new SwoovrPlaceOwner(o.Id, o.Name, c.DecidedAt ?? c.RequestedAt) })
            .ToDictionaryAsync(r => r.PlaceId, r => r.Owner, token);
    }

    /// <summary>
    /// A place's ownership for its Admin page. Admin also sees who decided or ended each claim, its verification reference,
    /// how many venue partner accounts belong to the owner, and how many places the owner holds; Support sees the rest.
    /// </summary>
    internal static async Task<SwoovrPlaceOwnership> ViewAsync(SwoovrDbContext db, SwoovrPlace place, bool admin, CancellationToken token)
    {
        var rows = await (from c in db.PlaceClaims.AsNoTracking()
                          join o in db.VenueOrganisations.AsNoTracking() on c.OrganisationId equals o.Id
                          where c.PlaceId == place.Id
                          orderby c.RequestedAt descending, c.Id
                          select new { Claim = c, o.Name }).ToListAsync(token);
        var staff = admin ? await SwoovrPlaceEndpoints.StaffNamesAsync(db, rows.SelectMany(r => new[] { r.Claim.DecidedBy, r.Claim.EndedBy }).OfType<Guid>().Distinct().ToList(), token) : [];
        string? By(Guid? id) => !admin || id is not { } who ? null : staff.GetValueOrDefault(who, "Staff");
        var views = rows.Select(r => new SwoovrPlaceClaimView(r.Claim.Id, r.Claim.OrganisationId, r.Name, PlaceOwnershipPolicy.Wire(r.Claim.Status), r.Claim.RequestedAt,
            r.Claim.DecidedAt, By(r.Claim.DecidedBy), admin ? r.Claim.Reference : null, r.Claim.EndedAt, By(r.Claim.EndedBy), r.Claim.EndReason)).ToList();
        var owner = rows.FirstOrDefault(r => r.Claim.Status == PlaceClaimStatus.Approved) is { } approved
            ? new SwoovrPlaceOwner(approved.Claim.OrganisationId, approved.Name, approved.Claim.DecidedAt ?? approved.Claim.RequestedAt) : null;
        int? partners = null, ownerPlaces = null;
        if (admin && owner is not null)
        {
            partners = await db.RoleGrants.AsNoTracking().Where(g => g.Role == AccountRole.VenuePartner && g.VenueId == owner.OrganisationId).Select(g => g.AccountId).Distinct().CountAsync(token);
            ownerPlaces = await db.SwoovrPlaces.AsNoTracking().CountAsync(p => p.ClaimedByVenueId == owner.OrganisationId, token);
        }
        return new SwoovrPlaceOwnership(place.Id, owner, views, admin, partners, ownerPlaces);
    }
}
