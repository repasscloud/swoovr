using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;
using static Swoovr.Api.Accounts.AdminEndpoints;

namespace Swoovr.Api.Accounts;

/// <summary>
/// D483 (#683, DEFAULT): Admin → Bots and the Bot controls on an account. Official bots stay admin-classified (Q11, D108):
/// Admin only; every change needs a sign-in within 15 minutes, and MFA verification through <see cref="MfaPrivilegedMiddleware"/>
/// (every /api/admin write); a conflict of interest keeps staff away from the account (§5); each change is audited with ids
/// and machine values only (D494: never a welcome's text). "Create bot profile" makes a members-realm account and profile that can never sign in
/// (<see cref="BotProfiles"/>): no Keycloak user is created and no token can resolve to it.
/// </summary>
public static class BotEndpoints
{
    public const int ListLimit = 200;

    public static void Map(WebApplication app)
    {
        // Issue 763 (D505): the bot's profile details and photo.
        BotProfileEndpoints.Map(app);
        var admin = app.MapGroup("/api/admin").RequireAuthorization();

        // Every bot account, including members an Admin reclassified as bots, apart from those a conflict of interest hides.
        admin.MapGet("/bots", async (ClaimsPrincipal user, AccountResolver accounts, CancellationToken token) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var excluded = StaffAccessEndpoints.ExcludedSubjects(db, current!.Account!.Id);
            var rows = await (from p in db.MemberProfiles
                              join a in db.Accounts on p.AccountId equals a.Id
                              where p.Bot && a.Realm == AccountRealm.Members && a.Status != AccountStatus.Deleted && !excluded.Contains(a.Id)
                              orderby a.CreatedAt descending
                              select new { a, p.DisplayName, p.BotWelcome }).Take(ListLimit).ToListAsync(token);
            var ids = rows.Select(r => r.a.Id).ToList();
            var modes = await db.BotModeAuthorisations.Where(b => ids.Contains(b.AccountId)).ToListAsync(token);
            var markets = await db.BotMarkets.Where(b => ids.Contains(b.AccountId)).ToListAsync(token);
            return Results.Ok(rows.Select(r => new BotProfileView(r.a.Id, r.DisplayName, Wire(r.a.Status), !BotProfiles.WithoutSignIn(r.a),
                modes.Where(m => m.AccountId == r.a.Id).Select(m => m.ModeId).Order(StringComparer.Ordinal).ToList(),
                markets.Where(m => m.AccountId == r.a.Id).Select(m => m.MarketId).Order(StringComparer.Ordinal).ToList(), r.a.CreatedAt, r.BotWelcome)).ToList());
        });

        // Create bot profile: an account and member profile with no sign-in credentials, listed only where authorised.
        admin.MapPost("/bots", async (BotProfileRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            var now = clock.GetUtcNow();
            if (!current!.RecentlyAuthenticated(now)) return Problem(StatusCodes.Status403Forbidden, ProblemCodes.StaleSession, "Sign in again to do this.");
            var db = accounts.Db!;
            var knownModes = await db.ConnectionModes.Select(m => m.Id).ToListAsync(token);
            var knownMarkets = await db.Markets.Select(m => m.Id).ToListAsync(token);
            switch (BotProfiles.Check(request.DisplayName, request.Modes, request.Markets, knownModes, knownMarkets, request.Welcome))
            {
                case BotProfileError.WelcomeTooLong or BotProfileError.WelcomeControlCharacters: return InvalidWelcome();
                case BotProfileError.UnknownMode: return Problem(StatusCodes.Status400BadRequest, ProblemCodes.UnknownMode, "Authorise only the four connection modes.");
                case BotProfileError.UnknownMarket: return Problem(StatusCodes.Status400BadRequest, ProblemCodes.UnknownMarket, "Assign only existing markets, or * for every open market.");
                case not BotProfileError.None:
                    return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidProfile, $"Give the bot a display name of up to {ProfileTextPolicy.DisplayNameMax} characters.");
            }
            var actor = current.Account!.Id;
            var modes = (request.Modes ?? []).Distinct().Order(StringComparer.Ordinal).ToList();
            var markets = (request.Markets ?? []).Distinct().Order(StringComparer.Ordinal).ToList();
            var id = Guid.NewGuid();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            db.Accounts.Add(new Account
            {
                Id = id, Issuer = BotProfiles.Issuer, Subject = BotProfiles.Subject(id), Realm = AccountRealm.Members,
                Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now,
            });
            // No date of birth and no policy acceptance: no person signed up. The age status is a staff record that the
            // profile belongs to an official bot, never an age check (discovery lists only adult statuses).
            db.MemberProfiles.Add(new MemberProfile
            {
                AccountId = id, Bot = true, DisplayName = ProfileTextPolicy.Clean(request.DisplayName), AgeStatus = AgeStatus.AdultOverride, AgeStatusAt = now,
                OnboardingCompletedAt = now, BotWelcome = BotProfiles.CleanWelcome(request.Welcome),
            });
            await db.SaveChangesAsync(token);
            Audit.Record(db, now, actor, "account", "bot.created", "account", id.ToString(), "without-sign-in");
            Authorise(db, id, modes, markets, actor, now);
            Audit.Record(db, now, actor, "account", "bot.modes-authorised", "account", id.ToString(), string.Join(",", modes));
            Audit.Record(db, now, actor, "account", "bot.markets-assigned", "account", id.ToString(), string.Join(",", markets));
            if (BotProfiles.CleanWelcome(request.Welcome) is not null) Audit.Record(db, now, actor, "account", "bot.welcome-set", "account", id.ToString());
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return Results.Created($"/api/admin/accounts/{id}", new BotProfileView(id, ProfileTextPolicy.Clean(request.DisplayName), Wire(AccountStatus.Active), false, modes, markets, now,
                BotProfiles.CleanWelcome(request.Welcome)));
        });

        // D494 (issue 735): set or clear (blank) a bot's welcome message. Only chats started after the change get the new text;
        // messages already sent stay as they were. The audit records that it changed, never the text.
        admin.MapPut("/accounts/{id:guid}/bot-welcome", async (Guid id, BotWelcomeRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken token) =>
        {
            var (current, denied) = await GateAsync(user, accounts, id, true, clock, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            if (await db.MemberProfiles.FindAsync([id], token) is not { Bot: true } profile)
                return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotABot, "That account isn't an official bot.");
            if (BotProfiles.CheckWelcome(request.Welcome) != BotProfileError.None) return InvalidWelcome();
            var welcome = BotProfiles.CleanWelcome(request.Welcome);
            if (profile.BotWelcome != welcome)
            {
                profile.BotWelcome = welcome;
                Audit.Record(db, clock.GetUtcNow(), current!.Account!.Id, "account", welcome is null ? "bot.welcome-cleared" : "bot.welcome-set", "account", id.ToString());
                await db.SaveChangesAsync(token);
            }
            return Results.Ok(new BotWelcomeView(welcome));
        });

        // One read for the account page's Bot section: whether it is a bot, whether it can sign in, and where it is listed.
        admin.MapGet("/accounts/{id:guid}/bot", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await GateAsync(user, accounts, id, false, clock, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var account = await db.Accounts.FindAsync([id], token);
            var profile = await db.MemberProfiles.FindAsync([id], token);
            if (account is null || profile is null) return Results.NotFound();
            var modes = profile.Bot ? await db.BotModeAuthorisations.Where(b => b.AccountId == id).Select(b => b.ModeId).ToListAsync(token) : [];
            var markets = profile.Bot ? await db.BotMarkets.Where(b => b.AccountId == id).Select(b => b.MarketId).ToListAsync(token) : [];
            return Results.Ok(new BotStateView(profile.Bot, !BotProfiles.WithoutSignIn(account), modes.Order(StringComparer.Ordinal).ToList(),
                markets.Order(StringComparer.Ordinal).ToList()));
        });
    }

    private static IResult InvalidWelcome() => Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidMessage,
        $"Write a welcome message of up to {BotProfiles.WelcomeMax:N0} characters, or leave it blank.");

    /// <summary>
    /// The bot routes' gate: an Admin, a sign-in within 15 minutes for a change, and no conflict of interest with the account.
    /// MFA verification for changes comes from <see cref="MfaPrivilegedMiddleware"/>.
    /// </summary>
    public static async Task<(CurrentAccount? Current, IResult? Denied)> GateAsync(ClaimsPrincipal user, AccountResolver accounts, Guid id, bool change,
        TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, token);
        if (denied is not null) return (null, denied);
        if (change && !current!.RecentlyAuthenticated(clock.GetUtcNow()))
            return (null, Problem(StatusCodes.Status403Forbidden, ProblemCodes.StaleSession, "Sign in again to do this."));
        if (await StaffAccessEndpoints.ExcludedAsync(accounts.Db!, current!.Account!.Id, [id], token)) return (null, StaffAccessEndpoints.Conflict());
        return (current, null);
    }

    /// <summary>Adds the authorisation rows for a new bot profile, and switches its own setting on in those modes (no one can sign in to do it).</summary>
    private static void Authorise(SwoovrDbContext db, Guid id, IReadOnlyList<string> modes, IReadOnlyList<string> markets, Guid actor, DateTimeOffset now)
    {
        db.BotModeAuthorisations.AddRange(modes.Select(m => new BotModeAuthorisation { AccountId = id, ModeId = m, AuthorisedAt = now, AuthorisedBy = actor }));
        db.MemberModes.AddRange(modes.Select(m => new MemberMode { AccountId = id, ModeId = m, Enabled = true, Visible = true, UpdatedAt = now }));
        db.BotMarkets.AddRange(markets.Select(m => new BotMarket { AccountId = id, MarketId = m, AuthorisedAt = now, AuthorisedBy = actor }));
    }

    /// <summary>
    /// A bot profile without sign-in can't switch its own modes on or off, so its setting follows the Admin's authorisation:
    /// on (and visible) in each authorised mode, off elsewhere. A bot that signs in keeps its own setting (Q11 rule 49).
    /// </summary>
    public static async Task FollowAuthorisationAsync(SwoovrDbContext db, Guid id, IReadOnlyCollection<string> modes, DateTimeOffset now, CancellationToken token)
    {
        var own = await db.MemberModes.Where(m => m.AccountId == id).ToListAsync(token);
        foreach (var row in own)
        {
            var on = modes.Contains(row.ModeId);
            if (row.Enabled != on || row.Visible != on) (row.Enabled, row.Visible, row.UpdatedAt) = (on, on, now);
        }
        db.MemberModes.AddRange(modes.Where(m => own.All(r => r.ModeId != m)).Select(m => new MemberMode { AccountId = id, ModeId = m, Enabled = true, Visible = true, UpdatedAt = now }));
    }
}
