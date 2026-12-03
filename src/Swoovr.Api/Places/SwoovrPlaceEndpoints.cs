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
        app.MapGet("/api/swoovr-places/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (_, denied) = await MemberAsync(user, accounts, token);
            if (denied is not null) return denied;
            var place = await accounts.Db!.SwoovrPlaces.AsNoTracking()
                .SingleOrDefaultAsync(p => p.Id == id && (p.Status == SwoovrPlaceStatus.Listed || p.Status == SwoovrPlaceStatus.Claimed), token);
            return place is null ? Results.NotFound() : Results.Ok(SwoovrPlaceDetailsMapping.Details(place, clock.GetUtcNow()));
        }).RequireAuthorization();

        var admin = app.MapGroup("/api/admin/swoovr-places").RequireAuthorization();
        admin.MapGet("", async (string? q, string? status, ClaimsPrincipal user, AccountResolver accounts, CancellationToken token) =>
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
            if (PlaceNames.Key(q ?? "") is { Length: > 0 } key)
            {
                if (key.Length > SwoovrPlacePolicy.SearchMax || key.Any(char.IsControl))
                    return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, $"Search with up to {SwoovrPlacePolicy.SearchMax} letters.");
                rows = Search(rows, key);
            }
            else rows = rows.OrderBy(p => p.NameKey).ThenBy(p => p.Id);
            var list = await rows.Take(SwoovrPlacePolicy.AdminLimit).ToListAsync(token);
            return Results.Ok(await ViewsAsync(db, list, current!.Allows(AccountRole.Admin), token));
        });
        admin.MapPost("", async (SwoovrPlaceRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, IPlacePhoneNormalizer phones, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            if (Invalid(request) is { } bad) return bad;
            var (db, now, actor) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            var place = new SwoovrPlace { Id = Guid.NewGuid(), Status = SwoovrPlaceStatus.Listed, AddedBy = actor, AddedAt = now };
            Apply(place, request, actor, now, phones);
            db.SwoovrPlaces.Add(place);
            Audit.Record(db, now, actor, "account", "swoovr-place.added", "swoovr-place", place.Id.ToString());
            await db.SaveChangesAsync(token);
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
            Apply(place, request, actor, now, phones);
            Audit.Record(db, now, actor, "account", "swoovr-place.updated", "swoovr-place", place.Id.ToString());
            await db.SaveChangesAsync(token);
            return Results.Ok((await ViewsAsync(db, [place], true, token)).Single());
        });
        // D523 (issue 821): a transient Google Maps preview for Support and Admin. No member route exists; it saves nothing
        // and the answer is never cached. Admins need MFA elevation like every other POST under /api/admin (D366).
        admin.MapPost("/google-preview", async (GooglePlacePreviewRequest? request, ClaimsPrincipal user, AccountResolver accounts,
            GooglePlacePreviewService previews, HttpContext context, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await previews.PreviewAsync(request?.Url, "staff:" + current!.Account!.Id, token));
        });
        // Retire hides it from members (meet-ups keep their own copy of its name and address); restore lists it again, as
        // claimed when a business holds it.
        admin.MapPost("/{id:guid}/{action:regex(^(retire|restore)$)}", async (Guid id, string action, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            var (db, now, actor) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            var place = await db.SwoovrPlaces.SingleOrDefaultAsync(p => p.Id == id, token);
            if (place is null) return Results.NotFound();
            var next = action == "retire" ? SwoovrPlaceStatus.Retired : place.ClaimedByVenueId is null ? SwoovrPlaceStatus.Listed : SwoovrPlaceStatus.Claimed;
            if (place.Status != next)
            {
                (place.Status, place.UpdatedBy, place.UpdatedAt) = (next, actor, now);
                Audit.Record(db, now, actor, "account", action == "retire" ? "swoovr-place.retired" : "swoovr-place.restored", "swoovr-place", place.Id.ToString());
                await db.SaveChangesAsync(token);
            }
            return Results.Ok((await ViewsAsync(db, [place], true, token)).Single());
        });
    }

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

    /// <summary>D528: the optional details. Null means "keep"; an empty string clears.</summary>
    private static string? DetailsProblem(SwoovrPlaceRequest r)
    {
        static bool Bad(string? value, int max) => SwoovrPlacePolicy.Clean(value) is { } text && (text.Length > max || text.Any(char.IsControl));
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
        var phone = phones.Normalize(place.Phone, place.CountryCode);
        (place.PhoneE164, place.PhoneCountryCode, place.PhoneAreaCode, place.PhoneSubscriber, place.PhoneExtension) =
            (phone?.E164, phone?.CountryCallingCode, phone?.AreaCode, phone?.Subscriber, phone?.Extension);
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

    private static async Task<List<SwoovrPlaceAdminView>> ViewsAsync(SwoovrDbContext db, IReadOnlyList<SwoovrPlace> rows, bool admin, CancellationToken token)
    {
        var ids = rows.SelectMany(p => new[] { p.AddedBy, p.UpdatedBy }).Distinct().ToList();
        var staff = await db.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id,
            a => string.Join(" ", new[] { a.RegisteredFirstName, a.RegisteredLastName }.Where(n => !string.IsNullOrWhiteSpace(n))) is { Length: > 0 } name ? name : a.Email ?? "Staff", token);
        return rows.Select(p => new SwoovrPlaceAdminView(p.Id, p.Name, SwoovrPlacePolicy.Wire(p.Kind), p.AddressLine1, p.AddressLine2, p.Suburb, p.State, p.Postcode,
            p.CountryCode, p.Latitude, p.Longitude, p.Phone, p.Website, SwoovrPlacePolicy.Wire(p.Status), SwoovrPlacePolicy.Address(p),
            staff.GetValueOrDefault(p.AddedBy), p.AddedAt, staff.GetValueOrDefault(p.UpdatedBy), p.UpdatedAt, admin,
            SwoovrPlaceDetailsMapping.Wire(p.OpeningHours), p.TimeZone, PlaceDetailsPolicy.Wire(p.PriceLevel), p.DependentLocality, p.RegionName,
            SwoovrPlaceDetailsMapping.Phone(p))).ToList();
    }
}
