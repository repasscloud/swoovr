using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Profiles;

/// <summary>
/// D526 (Q210 A, #59): the member's "Available for…" status. GET reads it, PUT sets or replaces it (the end is worked out
/// here, never sent by a client), DELETE ends it now. Cards and profiles read it through <see cref="ActiveAsync"/>, so an
/// ended status is never shown, and <see cref="AvailabilityPurgeWorker"/> deletes ended rows.
/// </summary>
public static class AvailabilityEndpoints
{
    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapGet("/me/availability", async (ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            return Results.Ok(View(await accounts.Db!.MemberAvailabilities.AsNoTracking().SingleOrDefaultAsync(a => a.AccountId == current!.Profile!.AccountId, cancellationToken),
                clock.GetUtcNow()));
        });
        api.MapPut("/me/availability", async (AvailabilityUpdate update, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (profile, db, now) = (current!.Profile!, accounts.Db!, clock.GetUtcNow());
            var modes = update.Modes?.Distinct().ToList();
            var enabled = (await (from m in db.MemberModes join c in db.ConnectionModes on m.ModeId equals c.Id
                                  where m.AccountId == profile.AccountId && m.Enabled && c.Available select m.ModeId).ToListAsync(cancellationToken)).ToHashSet();
            switch (AvailabilityPolicy.Check(update.Choice, modes, enabled, profile.Bot))
            {
                case AvailabilityPolicy.Refusal.None: break;
                case AvailabilityPolicy.Refusal.Bot: return Problem(StatusCodes.Status403Forbidden, ProblemCodes.NotAvailable, "Official bots don't set a status.");
                case AvailabilityPolicy.Refusal.UnknownChoice: return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Choose 2 hours, until midnight or this weekend.");
                case AvailabilityPolicy.Refusal.NoModes: return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Choose at least one mode to show it in.");
                default: return Problem(StatusCodes.Status400BadRequest, ProblemCodes.UnknownMode, "Choose modes you have switched on.");
            }
            var choice = AvailabilityPolicy.Parse(update.Choice)!.Value;
            var zone = await TimeZoneAsync(db, profile, now, cancellationToken);
            var row = await db.MemberAvailabilities.FindAsync([profile.AccountId], cancellationToken);
            if (row is null) db.MemberAvailabilities.Add(row = new MemberAvailability { AccountId = profile.AccountId });
            (row.Modes, row.Choice, row.TimeZone, row.Until, row.SetAt) = (modes!, choice, zone, AvailabilityPolicy.EndsAt(choice, zone, now), now);
            Audit.Record(db, now, profile.AccountId, "account", "availability.set", "account", profile.AccountId.ToString(), AvailabilityPolicy.Wire(choice));
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(View(row, now));
        });
        api.MapDelete("/me/availability", async (ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (profile, db, now) = (current!.Profile!, accounts.Db!, clock.GetUtcNow());
            if (await ForgetAsync(db, profile.AccountId, cancellationToken) > 0)
            {
                Audit.Record(db, now, profile.AccountId, "account", "availability.ended", "account", profile.AccountId.ToString());
                await db.SaveChangesAsync(cancellationToken);
            }
            return Results.Ok(View(null, now));
        });
    }

    internal static AvailabilityView View(MemberAvailability? row, DateTimeOffset now) => AvailabilityPolicy.Active(row, now)
        ? new(true, AvailabilityPolicy.Wire(row!.Choice), AvailabilityPolicy.Label(row.Choice), row.Until, row.Modes, row.TimeZone)
        : new(false, null, null, null, [], null);

    public static AvailableView Public(MemberAvailability row) => new(AvailabilityPolicy.Wire(row.Choice), AvailabilityPolicy.Label(row.Choice), row.Until);

    /// <summary>The owner's order (1 December 2026): an active checked-in trip's destination, else the Home city, else UTC.</summary>
    public static async Task<string> TimeZoneAsync(SwoovrDbContext db, MemberProfile member, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var trip = (await MarketEndpoints.ActiveTripsAsync(db, [member.AccountId], now, cancellationToken)).GetValueOrDefault(member.AccountId);
        var home = member.HomeGeoNameId is { } id ? await db.GeoCities.Where(c => c.GeoNameId == id).Select(c => c.TimeZone).FirstOrDefaultAsync(cancellationToken) : null;
        return AvailabilityPolicy.ZoneFor(trip.City?.TimeZone, home);
    }

    /// <summary>Active statuses for these accounts (ended ones are left out here, before the sweep deletes them).</summary>
    public static async Task<Dictionary<Guid, MemberAvailability>> ActiveAsync(SwoovrDbContext db, IReadOnlyCollection<Guid> accounts, DateTimeOffset now,
        CancellationToken cancellationToken) => accounts.Count == 0 ? [] :
        await db.MemberAvailabilities.AsNoTracking().Where(a => accounts.Contains(a.AccountId) && a.Until > now).ToDictionaryAsync(a => a.AccountId, cancellationToken);

    /// <summary>Deletes a member's status now (End now, a deletion request).</summary>
    public static Task<int> ForgetAsync(SwoovrDbContext db, Guid accountId, CancellationToken cancellationToken) =>
        db.MemberAvailabilities.Where(a => a.AccountId == accountId).ExecuteDeleteAsync(cancellationToken);

    /// <summary>Deletes every status that has ended. Readers apply the same rule, so a row waiting for this is never shown.</summary>
    public static Task<int> PurgeAsync(SwoovrDbContext db, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.MemberAvailabilities.Where(a => a.Until <= now).ExecuteDeleteAsync(cancellationToken);
}

/// <summary>D526: the "Available for…" sweep, every 15 minutes. Logs counts only.</summary>
public sealed class AvailabilityPurgeWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<AvailabilityPurgeWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(25), clock, stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var removed = await AvailabilityEndpoints.PurgeAsync(scope.ServiceProvider.GetRequiredService<SwoovrDbContext>(), clock.GetUtcNow(), stoppingToken);
                if (removed > 0) log.LogInformation("Availability sweep: {Removed} ended statuses deleted.", removed);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            { log.LogError("Availability sweep failed ({ErrorType}); it retries in 15 minutes.", error.GetType().Name); }
            await Task.Delay(AvailabilityPolicy.PurgeEvery, clock, stoppingToken);
        }
    }
}
