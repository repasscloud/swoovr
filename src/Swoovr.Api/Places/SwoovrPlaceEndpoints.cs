using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Places;

/// <summary>
/// D491 (issue 712, Q204 A): Swoovr places for meet-ups. Staff keep them in Admin › Places (Support can see them, Admin adds,
/// edits, retires and restores them; every change is audited with ids only). Members search the listed and claimed ones
/// from the meet-up form's place type-ahead. Named swoovr-places because /api/places is the GeoNames city search.
/// </summary>
public static class SwoovrPlaceEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/swoovr-places", async (string? q, ClaimsPrincipal user, AccountResolver accounts, CancellationToken token) =>
        {
            var (_, denied) = await MemberAsync(user, accounts, token);
            if (denied is not null) return denied;
            var key = PlaceNames.Key(q ?? "");
            if (key.Length is < SwoovrPlacePolicy.SearchMin or > SwoovrPlacePolicy.SearchMax || key.Any(char.IsControl))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, $"Type {SwoovrPlacePolicy.SearchMin} to {SwoovrPlacePolicy.SearchMax} letters of a place.");
            var db = accounts.Db!;
            var rows = await MemberSearch(db, key).ToListAsync(token);
            return Results.Ok(rows.Select(Match).ToList());
        }).RequireAuthorization();

        // D528 (issue 823): the place information card a member opens from a meet-up. Listed and claimed places only (a
        // retired one is 404, its meet-ups keep their own copy); staff-entered details only, never a provider call.
        // D532 (issue 828): with its approved cover photo (a short-lived member link, from Swoovr's own media store), if any.
        app.MapGet("/api/swoovr-places/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (_, denied) = await MemberAsync(user, accounts, token);
            if (denied is not null) return denied;
            var place = await accounts.Db!.SwoovrPlaces.AsNoTracking()
                .SingleOrDefaultAsync(p => p.Id == id && (p.Status == SwoovrPlaceStatus.Listed || p.Status == SwoovrPlaceStatus.Claimed), token);
            if (place is null) return Results.NotFound();
            var now = clock.GetUtcNow();
            var cover = accounts.Services.GetService<Media.MediaLinks>() is { } links ? await PlaceCoverEndpoints.MemberCoverAsync(accounts.Db!, links, place.Id, now, token) : null;
            return Results.Ok(SwoovrPlaceDetailsMapping.Details(place, now) with { Cover = cover });
        }).RequireAuthorization();

        var admin = app.MapGroup("/api/admin/swoovr-places").RequireAuthorization();
        // D529 (issue 824): Admin › Places lists by page (offset and limit, up to AdminLimit), filters by kind, and shows the
        // Needs attention view (view=attention). What each place needs comes from saved data only (PlaceAttention), never a
        // provider call.
        // D531 (issue 826): ownership=claimed|unclaimed|pending filters by owner (an approved claim) or a claim waiting.
        admin.MapGet("", async (string? q, string? status, string? kind, string? view, string? ownership, int? offset, int? limit, ClaimsPrincipal user, AccountResolver accounts,
            CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var rows = db.SwoovrPlaces.AsNoTracking();
            if (status is { Length: > 0 })
            {
                if (!Enum.TryParse<SwoovrPlaceStatus>(status, true, out var wanted) || int.TryParse(status, out _))
                    return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Status is listed, claimed or retired.");
                rows = rows.Where(p => p.Status == wanted);
            }
            if (kind is { Length: > 0 })
            {
                if (SwoovrPlacePolicy.Kind(kind) is not { } wantedKind) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Choose a listed kind of place.");
                rows = rows.Where(p => p.Kind == wantedKind);
            }
            if (!PlaceOwnershipPolicy.ValidFilter(ownership))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Ownership is claimed, unclaimed or pending.");
            rows = ownership switch
            {
                "claimed" => rows.Where(p => p.ClaimedByVenueId != null),
                "unclaimed" => rows.Where(p => p.ClaimedByVenueId == null),
                "pending" => rows.Where(p => db.PlaceClaims.Any(c => c.PlaceId == p.Id && c.Status == PlaceClaimStatus.Pending)),
                _ => rows,
            };
            if (view is { Length: > 0 } and not ("all" or "attention"))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "View is all or attention.");
            if (offset is < 0 or > 1_000_000 || limit is < 1 or > SwoovrPlacePolicy.AdminLimit)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, $"Ask for 1 to {SwoovrPlacePolicy.AdminLimit} places from a position of 0 or more.");
            var attention = await AttentionAsync(db, token);
            if (view == "attention")
            {
                var needing = attention.Keys.ToList();
                rows = rows.Where(p => needing.Contains(p.Id));
            }
            if (PlaceNames.Key(q ?? "") is { Length: > 0 } key)
            {
                if (key.Length > SwoovrPlacePolicy.SearchMax || key.Any(char.IsControl))
                    return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, $"Search with up to {SwoovrPlacePolicy.SearchMax} letters.");
                rows = Search(rows, key);
            }
            else rows = rows.OrderBy(p => p.NameKey).ThenBy(p => p.Id);
            var list = await rows.Skip(offset ?? 0).Take(limit ?? SwoovrPlacePolicy.AdminLimit).ToListAsync(token);
            return Results.Ok(await ViewsAsync(db, list, current!.Allows(AccountRole.Admin), token, attention));
        });
        // D529: one place, for its own page in Admin (Support reads it; Admin edits it).
        admin.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var place = await db.SwoovrPlaces.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, token);
            if (place is null) return Results.NotFound();
            return Results.Ok((await ViewsAsync(db, [place], current!.Allows(AccountRole.Admin), token, await AttentionAsync(db, token))).Single());
        });
        admin.MapPost("", async (SwoovrPlaceRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, IPlacePhoneNormalizer phones, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            if (Invalid(request) is { } bad) return bad;
            var (db, now, actor) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            var place = new SwoovrPlace { Id = Guid.NewGuid(), Status = SwoovrPlaceStatus.Listed, AddedBy = actor, AddedAt = now };
            Apply(place, request, actor, now, phones);
            // D530 (issue 825): a prefilled place keeps its Google Place ID (unique) and which fields staff kept from the preview.
            var prefilled = request.Source == SwoovrPlaceSources.GoogleMapsPrefill;
            if (prefilled && request.GooglePlaceId is { } placeId)
            {
                if (await LinkedElsewhereAsync(db, placeId, place.Id, token) is { } other) return Linked(other);
                place.GooglePlaceId = placeId;
            }
            place.FieldSources = PlaceProvenance.AfterSave(null, PlaceRechecks.Present(place), ProviderFields(request));
            db.SwoovrPlaces.Add(place);
            Audit.Record(db, now, actor, "account", "swoovr-place.added", "swoovr-place", place.Id.ToString(), SourceDetail(request));
            if (await SaveAsync(db, token) is { } refused) return refused;
            return Results.Ok((await ViewsAsync(db, [place], true, token)).Single());
        });
        admin.MapPut("/{id:guid}", async (Guid id, SwoovrPlaceRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, IPlacePhoneNormalizer phones,
            CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            if (Invalid(request) is { } bad) return bad;
            var (db, now, actor) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            var place = await db.SwoovrPlaces.SingleOrDefaultAsync(p => p.Id == id, token);
            if (place is null) return Results.NotFound();
            // D530: a changed field becomes manual (or provider-prefill-approved when the form kept a preview's suggestion);
            // an unchanged one keeps its source. Linking has its own route, so GooglePlaceId is ignored here.
            var before = PlaceRechecks.Current(place);
            Apply(place, request, actor, now, phones);
            place.FieldSources = PlaceProvenance.AfterSave(place.FieldSources, PlaceRechecks.Changed(before, place), ProviderFields(request));
            Audit.Record(db, now, actor, "account", "swoovr-place.updated", "swoovr-place", place.Id.ToString(), SourceDetail(request));
            if (await SaveAsync(db, token) is { } refused) return refused;
            return Results.Ok((await ViewsAsync(db, [place], true, token)).Single());
        });
        // D523 (issue 821): a transient Google Maps preview for Support and Admin. No member route exists; it saves nothing
        // and the answer is never cached. Admins need MFA elevation like every other POST under /api/admin (D366).
        // D529 (issue 824): a found preview also carries the suggested form values (D524 normaliser) and the saved places it
        // may repeat, so Admin can warn and link to them. Still nothing is saved or audited.
        admin.MapPost("/google-preview", async (GooglePlacePreviewRequest? request, ClaimsPrincipal user, AccountResolver accounts,
            GooglePlacePreviewService previews, PlaceDetailsNormalizer normalizer, HttpContext context, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            context.Response.Headers.CacheControl = "no-store";
            var preview = await previews.PreviewAsync(request?.Url, "staff:" + current!.Account!.Id, token);
            if (preview.Place is not { } found) return Results.Ok(preview);
            var prefill = GooglePlacePrefills.From(found, normalizer);
            var db = accounts.Db!;
            // PR 872 review: the suburb and map-point rule narrows the query before any limit, so a matching branch of a chain
            // is never cut off by other same-name places.
            var candidates = await GooglePlacePrefills.Candidates(db.SwoovrPlaces.AsNoTracking(), prefill).Take(GooglePlacePrefills.DuplicateLimit).ToListAsync(token);
            var duplicates = GooglePlacePrefills.Duplicates(candidates, prefill)
                .Select(Duplicate).ToList();
            // D530: the Swoovr place already linked to this Google Place ID, if any.
            var linked = await db.SwoovrPlaces.AsNoTracking().SingleOrDefaultAsync(p => p.GooglePlaceId == found.PlaceId, token);
            return Results.Ok(preview with { Prefill = prefill, Duplicates = duplicates, LinkedTo = linked is null ? null : Duplicate(linked) });
        });
        // D529: whether previews can run here, without calling Google, so Admin › Add a place can say so before anyone pastes a link.
        // D532 (issue 828): PhotoImport says whether a previewed Google photo may be kept as a cover here.
        admin.MapGet("/google-preview", async (ClaimsPrincipal user, AccountResolver accounts, IPlaceDetailsProvider provider, HttpContext context, CancellationToken token) =>
        {
            var (_, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            context.Response.Headers.CacheControl = "no-store";
            var import = accounts.Services.GetService<PlacePhotoSettings>()?.GoogleRehostAllowed == true;
            return Results.Ok(provider.Unavailable is { } why
                ? new GooglePlaceAvailability(false, PlaceLookupStatuses.Wire(why), PlaceLookupStatuses.Message(why), import)
                : new GooglePlaceAvailability(true, "ready", "Paste a Google Maps place link to retrieve its details.", import));
        });
        PlaceCoverEndpoints.Map(app);
        // D531 (issue 826): ownership (claims, organisations) under the same admin group's rules.
        PlaceOwnershipEndpoints.Map(app);
        // Retire hides it from members (meet-ups keep their own copy of its name and address); restore lists it again, as
        // claimed when a business holds it.
        admin.MapPost("/{id:guid}/{action:regex(^(retire|restore)$)}", async (Guid id, string action, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            var (db, now, actor) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            // D531 (PR 882 review): under the place row lock, so restore reads the owner as committed (claimed iff owned).
            var result = await new PlaceOwnershipService(db).RetireAsync(id, action == "retire", actor, now, token);
            if (result.Outcome == PlaceOwnershipOutcome.NotFound) return Results.NotFound();
            var place = await db.SwoovrPlaces.AsNoTracking().SingleAsync(p => p.Id == id, token);
            return Results.Ok((await ViewsAsync(db, [place], true, token)).Single());
        });
        MapChecks(admin);
    }

    // ---- D530 (issue 825): provider linkage and the manual re-run check ----

    private static void MapChecks(RouteGroupBuilder admin)
    {
        // Re-run check (Support and Admin): asks the provider about the stored Place ID, records only the outcome and time
        // (audited with the outcome word), and returns a transient comparison. Never retires, replaces or changes a field.
        admin.MapPost("/{id:guid}/check", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, IPlaceDetailsProvider provider,
            GooglePlaceLimits limits, GooglePlacePreviewService previews, PlaceDetailsNormalizer normalizer, HttpContext context, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            context.Response.Headers.CacheControl = "no-store";
            var (db, now, actor) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            var place = await db.SwoovrPlaces.SingleOrDefaultAsync(p => p.Id == id, token);
            if (place is null) return Results.NotFound();
            var saved = PlaceRechecks.Current(place);
            SwoovrPlaceCheck Quiet(string status, string message) =>
                new(status, message, place.Revision, place.LastCheckedAt, saved, null, [], [], null, null, null, GooglePlacePreviewService.Attribution);
            if (place.GooglePlaceId is not { } placeId) return Results.Ok(Quiet("not-linked", "This place isn't linked to Google Maps. Link it first."));
            if (provider.Unavailable is { } off) return Results.Ok(Quiet(PlaceLookupStatuses.Wire(off), CheckOff(off)));
            if (!limits.TryTake("staff:" + actor)) return Results.Ok(Quiet("rate-limited", PlaceLookupStatuses.Message(PlaceLookupStatus.RateLimited)));
            var result = await previews.DetailsAsync(placeId, token);
            if (result is not { Status: PlaceLookupStatus.Found, Place: { } found })
            {
                if (PlaceRechecks.Failure(result.Status) is not { } failed) return Results.Ok(Quiet(PlaceLookupStatuses.Wire(result.Status), PlaceLookupStatuses.Message(result.Status)));
                if (await RecordAsync(db, place, failed, now, actor, token) is { } stale) return stale;
                // The overall deadline (PR 872) is recorded as an error, and said as a timeout.
                return Results.Ok(result.Status == PlaceLookupStatus.Timeout
                    ? Quiet("timeout", "Google Maps didn't answer in time. Try the check again in a moment; nothing was changed.")
                    : Quiet(PlaceProvenance.Wire(failed), PlaceRechecks.Message(failed)));
            }
            var details = GooglePlacePreviewService.Details(found);
            var proposed = GooglePlacePrefills.From(details, normalizer);
            var outcome = PlaceRechecks.Outcome(place, proposed, details.BusinessStatus, details.PlaceId);
            var fields = PlaceRechecks.Fields(place, proposed, details.PlaceId);
            if (await RecordAsync(db, place, outcome, now, actor, token) is { } conflict) return conflict;
            return Results.Ok(new SwoovrPlaceCheck(PlaceProvenance.Wire(outcome), PlaceRechecks.Message(outcome), place.Revision, place.LastCheckedAt, saved, proposed, fields,
                Closed(details.BusinessStatus), PlaceRechecks.Fingerprint(details.PlaceId, details.BusinessStatus, proposed),
                details.PlaceId != placeId ? details.PlaceId : null, details.GoogleMapsUri, details.Attribution));
        });

        // Apply a check (Admin): each field opted in by name. The provider is asked again; the apply is refused when the place
        // changed since the check (Revision) or the provider now answers differently (Fingerprint). Applied values are stored
        // with the source provider-prefill-approved, only under the epic 820 approval (the provider is off until then).
        admin.MapPost("/{id:guid}/check/apply", async (Guid id, SwoovrPlaceCheckApply? request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            IPlaceDetailsProvider provider, GooglePlaceLimits limits, GooglePlacePreviewService previews, PlaceDetailsNormalizer normalizer, IPlacePhoneNormalizer phones,
            HttpContext context, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            context.Response.Headers.CacheControl = "no-store";
            var wanted = request?.Fields?.Where(f => f is not null).Distinct(StringComparer.Ordinal).ToList() ?? [];
            if (request is null || wanted.Count == 0 || wanted.Count > PlaceProvenance.Fields.Count + 1
                || wanted.Any(f => f != PlaceProvenance.PlaceId && !PlaceProvenance.Fields.Contains(f)) || request.Fingerprint is not { Length: > 0 and <= 64 })
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Choose at least one field from the check to take.");
            var (db, now, actor) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            var place = await db.SwoovrPlaces.SingleOrDefaultAsync(p => p.Id == id, token);
            if (place is null) return Results.NotFound();
            if (place.Revision != request.Revision) return Stale();
            if (place.GooglePlaceId is not { } placeId) return Problem(StatusCodes.Status409Conflict, "not-linked", "This place isn't linked to Google Maps any more.");
            if (provider.Unavailable is { } off) return Problem(StatusCodes.Status409Conflict, PlaceLookupStatuses.Wire(off), CheckOff(off));
            if (!limits.TryTake("staff:" + actor)) return Problem(StatusCodes.Status429TooManyRequests, "rate-limited", PlaceLookupStatuses.Message(PlaceLookupStatus.RateLimited));
            var result = await previews.DetailsAsync(placeId, token);
            if (result.Status == PlaceLookupStatus.Timeout) return TimedOut();
            if (result is not { Status: PlaceLookupStatus.Found, Place: { } found })
                return Problem(StatusCodes.Status409Conflict, "provider-changed", "Google Maps didn't give the same answer this time. Run the check again; nothing was changed.");
            var details = GooglePlacePreviewService.Details(found);
            var proposed = GooglePlacePrefills.From(details, normalizer);
            if (PlaceRechecks.Fingerprint(details.PlaceId, details.BusinessStatus, proposed) != request.Fingerprint)
                return Problem(StatusCodes.Status409Conflict, "provider-changed", "Google Maps' details changed since your check. Run the check again; nothing was changed.");
            var rows = PlaceRechecks.Fields(place, proposed, details.PlaceId);
            if (wanted.FirstOrDefault(f => rows.SingleOrDefault(r => r.Key == f) is not { Selectable: true }) is { } refusedField)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, $"The {refusedField} field can't be taken from this check (it is the same, Google Maps gave no value, or a partner supplied it).");
            if (wanted.Contains(PlaceProvenance.PlaceId) && await LinkedElsewhereAsync(db, details.PlaceId, place.Id, token) is { } other) return Linked(other);
            foreach (var field in wanted) PlaceRechecks.Apply(place, proposed, field, details.PlaceId, phones);
            if (SwoovrPlacePolicy.Problem(place.Name, SwoovrPlacePolicy.Wire(place.Kind), place.AddressLine1, place.AddressLine2, place.Suburb, place.State, place.Postcode, place.CountryCode,
                place.Latitude, place.Longitude, place.Phone, place.Website) is { } problem)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, problem);
            var sources = place.FieldSources is null ? new Dictionary<string, PlaceFieldSource>() : new Dictionary<string, PlaceFieldSource>(place.FieldSources);
            foreach (var field in wanted.Where(PlaceProvenance.Fields.Contains)) sources[field] = PlaceFieldSource.ProviderPrefillApproved;
            place.FieldSources = sources;
            var outcome = PlaceRechecks.Outcome(place, proposed, details.BusinessStatus, details.PlaceId);
            (place.LastCheckedAt, place.LastCheckOutcome, place.UpdatedBy, place.UpdatedAt) = (now, outcome, actor, now);
            var applied = PlaceProvenance.Fields.Append(PlaceProvenance.PlaceId).Where(wanted.Contains).ToList();
            Audit.Record(db, now, actor, "account", "swoovr-place.check-applied", "swoovr-place", place.Id.ToString(),
                $"fields={string.Join(',', applied)};outcome={PlaceProvenance.Wire(outcome)}");
            if (await SaveAsync(db, token) is { } refused) return refused;
            return Results.Ok(new SwoovrPlaceCheckApplied((await ViewsAsync(db, [place], true, token)).Single(), applied, PlaceProvenance.Wire(outcome)));
        });

        // Link review (Admin): a Google Maps link's place beside this place's own, independently sourced name, suburb, postcode
        // and map point, and any Swoovr place already linked to it. Nothing is saved; never merged automatically.
        admin.MapPost("/{id:guid}/link/review", async (Guid id, GooglePlacePreviewRequest? request, ClaimsPrincipal user, AccountResolver accounts,
            GooglePlacePreviewService previews, PlaceDetailsNormalizer normalizer, HttpContext context, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            context.Response.Headers.CacheControl = "no-store";
            var db = accounts.Db!;
            var place = await db.SwoovrPlaces.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, token);
            if (place is null) return Results.NotFound();
            var preview = await previews.PreviewAsync(request?.Url, "staff:" + current!.Account!.Id, token);
            if (preview.Place is not { } found)
                return Results.Ok(new SwoovrPlaceLinkReview(preview.Status, preview.Message, place.Revision, null, null, null, null, null, null, null, null, false, [], null,
                    GooglePlacePreviewService.Attribution));
            var prefill = GooglePlacePrefills.From(found, normalizer);
            var linked = await LinkedElsewhereAsync(db, found.PlaceId, place.Id, token);
            return Results.Ok(new SwoovrPlaceLinkReview("found", preview.Message, place.Revision, found.PlaceId, found.Name, found.FormattedAddress,
                prefill.Name is { } name ? PlaceNames.Key(name) == place.NameKey : null,
                prefill.Suburb is { } suburb ? PlaceNames.Key(suburb) == place.SuburbKey : null,
                prefill.Postcode is { } postcode && place.Postcode is { } saved ? string.Equals(postcode, saved, StringComparison.OrdinalIgnoreCase) : null,
                PlaceRechecks.Distance(place, prefill) is { } metres ? Math.Round(metres) : null,
                linked, place.GooglePlaceId == found.PlaceId, preview.Warnings.Where(w => w.StartsWith("closed", StringComparison.Ordinal)).ToList(), found.GoogleMapsUri, found.Attribution));
        });

        // Link (Admin): stores the reviewed Place ID after asking the provider for it again. Nothing else on the place changes.
        admin.MapPost("/{id:guid}/link", async (Guid id, SwoovrPlaceLinkRequest? request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            IPlaceDetailsProvider provider, GooglePlaceLimits limits, GooglePlacePreviewService previews, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            if (request?.PlaceId is not { } placeId || !PlaceProvenance.ValidPlaceId(placeId))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Review a Google Maps link before linking it.");
            var (db, now, actor) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            var place = await db.SwoovrPlaces.SingleOrDefaultAsync(p => p.Id == id, token);
            if (place is null) return Results.NotFound();
            if (place.Revision != request.Revision) return Stale();
            if (await LinkedElsewhereAsync(db, placeId, place.Id, token) is { } other) return Linked(other);
            if (provider.Unavailable is { } off) return Problem(StatusCodes.Status409Conflict, PlaceLookupStatuses.Wire(off), CheckOff(off));
            if (!limits.TryTake("staff:" + actor)) return Problem(StatusCodes.Status429TooManyRequests, "rate-limited", PlaceLookupStatuses.Message(PlaceLookupStatus.RateLimited));
            var result = await previews.DetailsAsync(placeId, token);
            if (result.Status == PlaceLookupStatus.Timeout) return TimedOut();
            if (result is not { Status: PlaceLookupStatus.Found, Place: { } found })
                return Problem(StatusCodes.Status409Conflict, PlaceLookupStatuses.Wire(result.Status), PlaceLookupStatuses.Message(result.Status) + " Nothing was linked.");
            // Google can give a newer ID for the same place; that one is stored, and must be free too.
            if (found.PlaceId != placeId && (!PlaceProvenance.ValidPlaceId(found.PlaceId) || await LinkedElsewhereAsync(db, found.PlaceId, place.Id, token) is not null))
                return Problem(StatusCodes.Status409Conflict, "provider-changed", "Google Maps gave a different place this time. Review the link again; nothing was linked.");
            (place.GooglePlaceId, place.LastCheckedAt, place.LastCheckOutcome, place.UpdatedBy, place.UpdatedAt) = (found.PlaceId, now, PlaceCheckOutcome.Found, actor, now);
            Audit.Record(db, now, actor, "account", "swoovr-place.linked", "swoovr-place", place.Id.ToString());
            if (await SaveAsync(db, token) is { } refused) return refused;
            return Results.Ok((await ViewsAsync(db, [place], true, token)).Single());
        });

        // Unlink (Admin): forgets the Place ID and the last check. The place's own values stay as they are.
        admin.MapPost("/{id:guid}/unlink", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            var (db, now, actor) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            var place = await db.SwoovrPlaces.SingleOrDefaultAsync(p => p.Id == id, token);
            if (place is null) return Results.NotFound();
            if (place.GooglePlaceId is not null)
            {
                (place.GooglePlaceId, place.LastCheckedAt, place.LastCheckOutcome, place.UpdatedBy, place.UpdatedAt) = (null, null, null, actor, now);
                Audit.Record(db, now, actor, "account", "swoovr-place.unlinked", "swoovr-place", place.Id.ToString());
                if (await SaveAsync(db, token) is { } refused) return refused;
            }
            return Results.Ok((await ViewsAsync(db, [place], true, token)).Single());
        });
    }

    private static string CheckOff(PlaceLookupStatus off) => off == PlaceLookupStatus.MissingKey
        ? "Google Maps isn't set up on this server, so places can't be checked with it. Their details stay as staff entered them."
        : "Google Maps is turned off, so places can't be checked with it. Their details stay as staff entered them.";

    /// <summary>D530: the overall provider deadline (PR 872) passed; nothing was changed.</summary>
    private static IResult TimedOut() =>
        Problem(StatusCodes.Status504GatewayTimeout, "timeout", "Google Maps didn't answer in time. Try again in a moment; nothing was changed.");

    private static IResult Stale() =>
        Problem(StatusCodes.Status409Conflict, "stale", "This place changed since you loaded it. Reload it and run the check again; nothing was changed.");

    private static IResult Linked(SwoovrPlaceDuplicate other) =>
        Problem(StatusCodes.Status409Conflict, "place-linked", $"That Google Maps place is already linked to another Swoovr place ({other.Id}). Open it instead; places are never merged automatically.");

    private static SwoovrPlaceDuplicate Duplicate(SwoovrPlace p) => new(p.Id, p.Name, SwoovrPlacePolicy.Address(p), SwoovrPlacePolicy.Wire(p.Status));

    private static async Task<SwoovrPlaceDuplicate?> LinkedElsewhereAsync(SwoovrDbContext db, string placeId, Guid self, CancellationToken token) =>
        await db.SwoovrPlaces.AsNoTracking().Where(p => p.GooglePlaceId == placeId && p.Id != self).Select(p => (SwoovrPlace?)p).FirstOrDefaultAsync(token) is { } other
            ? Duplicate(other) : null;

    /// <summary>The fields a prefilled save says it kept from the preview; none for a manual save.</summary>
    private static IReadOnlySet<string> ProviderFields(SwoovrPlaceRequest r) =>
        r.Source == SwoovrPlaceSources.GoogleMapsPrefill ? (r.ProviderFields ?? []).Where(PlaceProvenance.Fields.Contains).ToHashSet(StringComparer.Ordinal) : new HashSet<string>();

    /// <summary>Records a check's outcome and time, audited with the outcome word only.</summary>
    private static async Task<IResult?> RecordAsync(SwoovrDbContext db, SwoovrPlace place, PlaceCheckOutcome outcome, DateTimeOffset now, Guid actor, CancellationToken token)
    {
        (place.LastCheckedAt, place.LastCheckOutcome) = (now, outcome);
        Audit.Record(db, now, actor, "account", "swoovr-place.checked", "swoovr-place", place.Id.ToString(), "outcome=" + PlaceProvenance.Wire(outcome));
        return await SaveAsync(db, token);
    }

    /// <summary>Saves, turning a concurrent change (row version) or a Place ID another place took meanwhile into a 409.</summary>
    private static async Task<IResult?> SaveAsync(SwoovrDbContext db, CancellationToken token)
    {
        try { await db.SaveChangesAsync(token); return null; }
        catch (DbUpdateConcurrencyException) { return Stale(); }
        catch (DbUpdateException error) when (error.InnerException is Npgsql.PostgresException { SqlState: "23505", ConstraintName: "ix_swoovr_places_google_place_id" })
        {
            return Problem(StatusCodes.Status409Conflict, "place-linked", "That Google Maps place was just linked to another Swoovr place. Open it instead; places are never merged automatically.");
        }
    }

    private static IReadOnlyList<string> Closed(string? businessStatus) => businessStatus switch
    {
        "CLOSED_PERMANENTLY" => ["closed-permanently"],
        "CLOSED_TEMPORARILY" => ["closed-temporarily"],
        _ => [],
    };

    /// <summary>What a member's type-ahead offers for a search key (PlaceNames.Key): listed and claimed places only.</summary>
    public static IQueryable<SwoovrPlace> MemberSearch(SwoovrDbContext db, string key) =>
        Search(db.SwoovrPlaces.AsNoTracking().Where(p => p.Status == SwoovrPlaceStatus.Listed || p.Status == SwoovrPlaceStatus.Claimed), key)
            .Take(SwoovrPlacePolicy.SearchLimit);

    /// <summary>Names that start with the text first, then names or suburbs that contain it; LIKE wildcards escaped.</summary>
    public static IQueryable<SwoovrPlace> Search(IQueryable<SwoovrPlace> rows, string key)
    {
        var escaped = key.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
        var (prefix, anywhere) = (escaped + "%", "%" + escaped + "%");
        return rows.Where(p => EF.Functions.Like(p.NameKey, anywhere, @"\") || EF.Functions.Like(p.SuburbKey!, anywhere, @"\"))
            .OrderBy(p => EF.Functions.Like(p.NameKey, prefix, @"\") ? 0 : 1).ThenBy(p => p.NameKey).ThenBy(p => p.Id);
    }

    private static IResult? Invalid(SwoovrPlaceRequest r) =>
        (SwoovrPlacePolicy.Problem(r.Name, r.Kind, r.AddressLine1, r.AddressLine2, r.Suburb, r.State, r.Postcode, r.Country, r.Latitude, r.Longitude, r.Phone, r.Website)
            ?? DetailsProblem(r)) is { } problem
            ? Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, problem) : null;

    /// <summary>D529: the audit entry's detail says where the saved values came from (no place content, ids only otherwise).</summary>
    private static string? SourceDetail(SwoovrPlaceRequest r) => r.Source == SwoovrPlaceSources.GoogleMapsPrefill ? "source=" + SwoovrPlaceSources.GoogleMapsPrefill : null;

    /// <summary>D528: the optional details. Null means "keep"; an empty string clears.</summary>
    private static string? DetailsProblem(SwoovrPlaceRequest r)
    {
        static bool Bad(string? value, int max) => SwoovrPlacePolicy.Clean(value) is { } text && (text.Length > max || text.Any(char.IsControl));
        if (r.Source is not (null or SwoovrPlaceSources.Manual or SwoovrPlaceSources.GoogleMapsPrefill)) return "Source is manual or google-maps-prefill.";
        // D530: a prefilled save's Place ID and kept fields.
        if (r.GooglePlaceId is not null && !PlaceProvenance.ValidPlaceId(r.GooglePlaceId)) return "That Google Maps place ID isn't valid.";
        if (r.ProviderFields is { } kept && (kept.Count > PlaceProvenance.Fields.Count || kept.Any(f => !PlaceProvenance.Fields.Contains(f))))
            return "Provider fields are name, kind, address, map-point, phone, website, hours or price-level.";
        if (r.PhoneExtension is { } ext && (ext.Length is 0 or > PlaceRechecks.PhoneExtensionMax || !ext.All(char.IsAsciiDigit)))
            return $"A phone extension is 1 to {PlaceRechecks.PhoneExtensionMax} digits.";
        if (SwoovrPlaceDetailsMapping.Hours(r.Hours).Problem is { } hours) return hours;
        if (SwoovrPlacePolicy.Clean(r.TimeZone) is not null && !PlaceDetailsPolicy.ValidTimeZone(r.TimeZone?.Trim()))
            return "Choose the venue's time zone by its IANA name, for example Australia/Adelaide.";
        if (r.PriceLevel is not null && !PlaceDetailsPolicy.TryPriceLevel(r.PriceLevel, out _))
            return "Price level is unknown, free, inexpensive, moderate, expensive or very-expensive.";
        if (Bad(r.DependentLocality, PlaceDetailsPolicy.DependentLocalityMax)) return $"Keep the locality within the town to {PlaceDetailsPolicy.DependentLocalityMax} characters.";
        if (Bad(r.RegionName, PlaceDetailsPolicy.RegionNameMax)) return $"Keep the region's full name to {PlaceDetailsPolicy.RegionNameMax} characters.";
        return null;
    }

    private static void Apply(SwoovrPlace place, SwoovrPlaceRequest r, Guid actor, DateTimeOffset now, IPlacePhoneNormalizer phones)
    {
        place.Name = SwoovrPlacePolicy.Clean(r.Name)!;
        place.NameKey = PlaceNames.Key(place.Name);
        place.Kind = SwoovrPlacePolicy.Kind(r.Kind)!.Value;
        (place.AddressLine1, place.AddressLine2) = (SwoovrPlacePolicy.Clean(r.AddressLine1)!, SwoovrPlacePolicy.Clean(r.AddressLine2));
        place.Suburb = SwoovrPlacePolicy.Clean(r.Suburb)!;
        place.SuburbKey = PlaceNames.Key(place.Suburb);
        (place.State, place.Postcode) = (SwoovrPlacePolicy.Clean(r.State), SwoovrPlacePolicy.Clean(r.Postcode));
        place.CountryCode = SwoovrPlacePolicy.Clean(r.Country)!.ToUpperInvariant();
        (place.Latitude, place.Longitude) = (r.Latitude, r.Longitude);
        (place.Phone, place.Website) = (SwoovrPlacePolicy.Clean(r.Phone), SwoovrPlacePolicy.Clean(r.Website));
        // D528: the phone's parts follow the number as saved (the place's country reads a national form); one libphonenumber
        // can't read leaves them empty, and the card shows the number as entered.
        // D530 (PR 879 review): an extension already known for the same number (from an applied check) is kept.
        // D530 (PR 879 review): a prefilled save that kept the suggested phone also keeps the preview's structured extension
        // (the phone field has no room for one). A phone staff typed or changed is parsed as usual.
        if (r.Source == SwoovrPlaceSources.GoogleMapsPrefill && r.ProviderFields?.Contains(PlaceProvenance.Phone) == true && r.PhoneExtension is { } extension
            && phones.Normalize(place.Phone, place.CountryCode) is { } kept)
            PlaceRechecks.SetPhone(place, phones, kept.E164, extension);
        else PlaceRechecks.SetPhone(place, phones, place.PhoneE164, place.PhoneExtension);
        // D528: optional details; left out they keep what is saved (older clients), blank clears.
        if (r.Hours is not null) place.OpeningHours = SwoovrPlaceDetailsMapping.Hours(r.Hours).Hours is { Days.Count: > 0 } hours ? hours : null;
        if (r.TimeZone is not null) place.TimeZone = SwoovrPlacePolicy.Clean(r.TimeZone);
        if (r.PriceLevel is not null && PlaceDetailsPolicy.TryPriceLevel(r.PriceLevel, out var level)) place.PriceLevel = level;
        if (r.DependentLocality is not null) place.DependentLocality = SwoovrPlacePolicy.Clean(r.DependentLocality);
        if (r.RegionName is not null) place.RegionName = SwoovrPlacePolicy.Clean(r.RegionName);
        (place.UpdatedBy, place.UpdatedAt) = (actor, now);
    }

    public static SwoovrPlaceMatch Match(SwoovrPlace p) =>
        new(p.Id, p.Name, SwoovrPlacePolicy.Wire(p.Kind), SwoovrPlacePolicy.Address(p), p.Status == SwoovrPlaceStatus.Claimed);

    /// <summary>D529: what each listed or claimed place needs, from saved data only (a light projection of every such place).</summary>
    private static async Task<IReadOnlyDictionary<Guid, (IReadOnlyList<PlaceAttentionReason> Reasons, IReadOnlyList<Guid> DuplicateOf)>> AttentionAsync(SwoovrDbContext db, CancellationToken token) =>
        PlaceAttention.Find(await db.SwoovrPlaces.AsNoTracking().Where(p => p.Status != SwoovrPlaceStatus.Retired)
            .Select(p => new PlaceAttentionFacts(p.Id, p.NameKey, p.SuburbKey, p.Postcode, p.CountryCode, p.Latitude, p.Longitude, p.OpeningHours != null, p.TimeZone != null, p.Status,
                p.GooglePlaceId != null ? p.LastCheckOutcome : null))
            .ToListAsync(token));

    private static async Task<List<SwoovrPlaceAdminView>> ViewsAsync(SwoovrDbContext db, IReadOnlyList<SwoovrPlace> rows, bool admin, CancellationToken token,
        IReadOnlyDictionary<Guid, (IReadOnlyList<PlaceAttentionReason> Reasons, IReadOnlyList<Guid> DuplicateOf)>? attention = null)
    {
        var ids = rows.SelectMany(p => new[] { p.AddedBy, p.UpdatedBy }).Distinct().ToList();
        var staff = await StaffNamesAsync(db, ids, token);
        // D531: the owner (approved claim) and waiting claims, for the Ownership column and the place page's head.
        var placeIds = rows.Select(p => p.Id).ToList();
        var owners = await PlaceOwnershipEndpoints.OwnersAsync(db, rows, token);
        var pending = await db.PlaceClaims.AsNoTracking().Where(c => placeIds.Contains(c.PlaceId) && c.Status == PlaceClaimStatus.Pending)
            .GroupBy(c => c.PlaceId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, token);
        return rows.Select(p => new SwoovrPlaceAdminView(p.Id, p.Name, SwoovrPlacePolicy.Wire(p.Kind), p.AddressLine1, p.AddressLine2, p.Suburb, p.State, p.Postcode,
            p.CountryCode, p.Latitude, p.Longitude, p.Phone, p.Website, SwoovrPlacePolicy.Wire(p.Status), SwoovrPlacePolicy.Address(p),
            staff.GetValueOrDefault(p.AddedBy), p.AddedAt, staff.GetValueOrDefault(p.UpdatedBy), p.UpdatedAt, admin,
            SwoovrPlaceDetailsMapping.Wire(p.OpeningHours), p.TimeZone, PlaceDetailsPolicy.Wire(p.PriceLevel), p.DependentLocality, p.RegionName,
            SwoovrPlaceDetailsMapping.Phone(p),
            attention is null ? null : attention.TryGetValue(p.Id, out var needs) ? needs.Reasons.Select(PlaceAttention.Wire).ToList() : [],
            attention is null ? null : attention.TryGetValue(p.Id, out var twins) ? twins.DuplicateOf : [],
            p.GooglePlaceId, p.LastCheckedAt, p.LastCheckOutcome is { } outcome ? PlaceProvenance.Wire(outcome) : null,
            p.FieldSources?.ToDictionary(f => f.Key, f => PlaceProvenance.Wire(f.Value)), p.Revision,
            owners.GetValueOrDefault(p.Id), pending.GetValueOrDefault(p.Id))).ToList();
    }

    /// <summary>Staff display names (registered name, else email) for the "by" columns.</summary>
    internal static Task<Dictionary<Guid, string>> StaffNamesAsync(SwoovrDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken token) =>
        db.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id,
            a => string.Join(" ", new[] { a.RegisteredFirstName, a.RegisteredLastName }.Where(n => !string.IsNullOrWhiteSpace(n))) is { Length: > 0 } name ? name : a.Email ?? "Staff", token);
}
