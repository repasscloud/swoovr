using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Domain;
using static Swoovr.Api.Accounts.AccountEndpoints;
namespace Swoovr.Api.Media;

/// <summary>Signed staff links are not independent privilege: recheck the recipient's live authority and MFA at delivery.</summary>
public static class MfaEvidenceAccess
{
    public static bool StaffVariant(string variant)=>variant is "review" or "case" or "inspection" or "appeal" or "verification" or "handoff";
    public static async Task<IResult?> CheckAsync(Guid media,Guid owner,string variant,ClaimsPrincipal user,AccountResolver accounts,DateTimeOffset now,CancellationToken ct)
    {
        if(!StaffVariant(variant))return null;
        var current=await accounts.ResolveAsync(user,ct);if(current is null)return Results.Unauthorized();
        if(current.Account is null||accounts.Db is null)return Results.Forbid();
        var allowed=variant switch
        {
            "case"=>current.Allows(AccountRole.Admin)||current.Allows(AccountRole.Legal),
            "appeal"=>current.Allows(AccountRole.Admin),
            // PR 926 review (D556): a bot request's photo, for the staff who may work the request (as reading it: Support or Admin).
            "handoff"=>current.Allows(AccountRole.Admin)||current.Allows(AccountRole.Support),
            _=>current.Allows(AccountRole.Admin)||current.Allows(AccountRole.Support),
        };
        if(!allowed)return Results.Forbid();
        var db=accounts.Db;var actor=current.Account.Id;var since=now-MediaPolicy.LinkLifetime;
        // A link obtained by somebody else is never enough, even for another staff member.
        if(!await db.MediaReviewViews.AnyAsync(v=>v.MediaId==media&&v.ActorAccountId==actor&&v.At>=since&&v.At<=now,ct))return Results.Forbid();
        if(await StaffAccessEndpoints.ExcludedAsync(db,actor,[owner],ct))return StaffAccessEndpoints.Conflict();
        // PR 610 review: Photo Verified evidence needs a current safety acknowledgement at delivery too.
        if(variant=="verification"&&await PhotoReviewWorkflows.AckUntilAsync(db,actor,now,ct)is null)return PhotoReviewWorkflows.AckRequired();
        if(current.Allows(AccountRole.Admin)||current.Allows(AccountRole.TrustSafety))
            if(!await MfaElevationService.HasAsync(current,user,db,accounts.Services.GetRequiredService<IConfiguration>(),now,ct))return MfaElevationService.Required();
        if(variant=="handoff")
        {
            // PR 926 review (D556): only for a request whose thread names the photo, which this staff member opened from that
            // request (a recorded view), with a recent sign-in and no conflict with its member or bot, as at the photo view.
            if(!current.RecentlyAuthenticated(now))return Problem(StatusCodes.Status403Forbidden,Swoovr.Contracts.ProblemCodes.StaleSession,"Sign in again to do this.");
            var requests=await db.BotHandoffMessages.Where(m=>m.MediaId==media&&!m.FromTeam).Join(db.BotHandoffs,m=>m.HandoffId,h=>h.Id,(m,h)=>new{h.Id,h.MemberAccountId,h.BotAccountId}).ToListAsync(ct);
            var opened=false;
            foreach(var request in requests)
            {
                var purpose=$"bot-handoff {request.Id:N}";
                if(!await db.MediaReviewViews.AnyAsync(v=>v.MediaId==media&&v.ActorAccountId==actor&&v.Purpose==purpose&&v.At>=since&&v.At<=now,ct))continue;
                if(request.MemberAccountId!=owner||await StaffAccessEndpoints.ExcludedAsync(db,actor,[request.MemberAccountId,request.BotAccountId],ct))return StaffAccessEndpoints.Conflict();
                opened=true;
            }
            if(!opened)return Results.Forbid();
        }
        if(variant=="case")
        {
            var key=media.ToString();
            var cases=await db.CaseEvidence.Where(e=>e.MediaIds!=null&&e.MediaIds.Contains(media)||e.Snapshot!=null&&e.Snapshot.Contains(key)).Select(e=>e.CaseId).Distinct().ToListAsync(ct);
            foreach(var caseId in cases)
                if(await StaffAccessEndpoints.ExcludedAsync(db,actor,await Swoovr.Api.Retention.SafetyRetention.CaseAccountsAsync(db,caseId,ct),ct))return StaffAccessEndpoints.Conflict();
        }
        Audit.Record(db,now,actor,"account","media.staff-link-read","media",media.ToString(),variant);await db.SaveChangesAsync(ct);
        return null;
    }
}
