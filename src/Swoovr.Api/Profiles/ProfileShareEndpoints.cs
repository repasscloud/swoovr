using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Profiles;

/// <summary>
/// Issue 573 (D547): private profile sharing. A member makes a link to a profile in one mode (their own, or someone else's
/// they can see there, not in Dating) and shares it through the browser's share sheet or by copying it. The link holds one
/// opaque token (ProfileSharePolicy) and nothing is stored. Opening it needs a member sign-in, and it leads to the profile
/// only when that member can already see it in that mode, by the profile view's own rule (OpensAsync, D448). Everyone else
/// gets one identical 404, so a link never shows whether the profile exists, which mode it was shared in, or a block.
/// </summary>
public static class ProfileShareEndpoints
{
    private const string Unavailable = "That profile isn't available.";

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapPost("/profile-shares", async (ProfileShareRequest request, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration,
            TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, token);
            if (denied is not null) return denied;
            if (ShareKey(accounts) is not { } shareKey) return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.NotAvailable, "Sharing isn't available right now.");
            var (db, me, now) = (accounts.Db!, current!.Profile!, clock.GetUtcNow());
            var mode = request.Mode?.Trim() ?? "";
            if (!await db.ConnectionModes.AnyAsync(m => m.Id == mode && m.Available, token))
                return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, Unavailable);
            Guid target;
            if (request.Profile is null || request.Profile == me.PublicId)
            {
                // Your own profile: only a mode you have on, visible and not paused, so the link can open for someone.
                var own = await db.MemberModes.AsNoTracking().SingleOrDefaultAsync(m => m.AccountId == me.AccountId && m.ModeId == mode, token);
                if (own is not { Enabled: true, Visible: true, PausedAt: null })
                    return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "Turn this mode on and show your profile in it to share it.");
                target = me.PublicId;
            }
            else
            {
                // Someone else's: only in a mode the profile opens in for you now, and never Dating (D547).
                var opened = await ProfileEndpoints.OpensAsync(db, configuration, me, request.Profile.Value, now, token);
                if (opened?.Modes is not { } modes || !modes.Contains(mode) || !ProfileSharePolicy.MayShare(mode, own: false))
                    return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, Unavailable);
                target = request.Profile.Value;
            }
            var expires = now + ProfileSharePolicy.Lifetime;
            var sealedToken = ProfileSharePolicy.Seal(shareKey, target, mode, expires);
            return Results.Ok(new ProfileShareLink("/p/" + sealedToken, expires));
        });
        api.MapGet("/profile-shares/{shareToken}", async (string shareToken, HttpContext context, ClaimsPrincipal user, AccountResolver accounts,
            IConfiguration configuration, TimeProvider clock, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var (current, denied) = await MemberAsync(user, accounts, token);
            if (denied is not null) return denied;
            var (db, me, now) = (accounts.Db!, current!.Profile!, clock.GetUtcNow());
            var shared = ShareKey(accounts) is { } shareKey ? ProfileSharePolicy.Open(shareKey, shareToken, now) : null;
            if (shared is not var (publicId, mode)) return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, Unavailable);
            if (publicId == me.PublicId) return Results.Ok(new ProfileShareTarget(publicId, mode, Own: true));
            // The profile view's own rule: no block either way, an active account, the mode on and visible on both sides
            // (or a connection in it), and market reach. Any failure reads exactly like a bad or expired link. A Dating link
            // can only have been made by the member themselves (MayShare), so it opens like any other.
            var opened = await ProfileEndpoints.OpensAsync(db, configuration, me, publicId, now, token);
            if (opened?.Modes is not { } modes || !modes.Contains(mode))
                return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, Unavailable);
            return Results.Ok(new ProfileShareTarget(publicId, mode, Own: false));
        });
    }

    /// <summary>The share key: derived from `Media:LinkKey` (or its founder-secret fallback) with its own label, so hosted
    /// environments need no new secret. Null when no media link key is configured.</summary>
    private static byte[]? ShareKey(AccountResolver accounts) =>
        accounts.Services.GetService<Media.MediaLinks>()?.Key is { } linkKey ? ProfileSharePolicy.DeriveKey(linkKey) : null;
}
