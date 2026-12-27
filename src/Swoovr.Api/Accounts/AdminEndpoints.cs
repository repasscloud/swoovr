using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Bots;
using Swoovr.Api.Profiles;
using Swoovr.Api.Verification;
using Swoovr.Contracts;
using Swoovr.Domain;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Accounts;

/// <summary>
/// Staff-only account administration. Every route needs the staff area (Entra SSO, or the
/// root admin with password + OTP) from application records, never from a token claim.
/// </summary>
public static class AdminEndpoints
{
    public static void Map(WebApplication app)
    {
        var admin = app.MapGroup("/api/admin").RequireAuthorization();

        // A landing projection is not a general staff permission. Every resource keeps its own existing gate.
        admin.MapGet("/workspace", async (ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration, TimeProvider clock, CancellationToken token) =>
        {
            var current = await accounts.ResolveAsync(user, token);
            if (current is null) return Results.Unauthorized();
            if (current.Account is null) return Problem(503, ProblemCodes.PersistenceUnavailable, "Accounts are unavailable.");
            var business = current.Allows(AccountRole.Business);
            var administration = current.Allows(AccountRole.Admin);
            var support = current.Allows(AccountRole.Support);
            var legal = current.Allows(AccountRole.Legal);
            var billing = current.AllowsBilling(BillingPermission.None);
            // Issue 440: the waiting date of birth reviews, for the navigation and overview of those who may open the queue.
            var dobReviews = administration ? await accounts.Db!.DobReviews.CountAsync(r => r.ResolvedAt == null, token) : (int?)null;
            var escalations = administration ? await EscalationEndpoints.VisibleTo(accounts.Db!, current.Account.Id).CountAsync(e => e.ResolvedAt == null, token) : (int?)null;
            // D461 (#643): Photo Verified requests this staff member can decide, for the navigation and the overview.
            var photoVerified = administration || support ? (await PhotoVerificationEndpoints.SummaryAsync(accounts.Db!, current.Account.Id, token)).Waiting : (int?)null;
            // Issue 689: the open name reviews an Admin can decide (the Name changes queue), like the date of birth count.
            var nameReviews = administration ? await accounts.Db!.NameChangeReviews.CountAsync(r => r.ResolvedAt == null, token) : (int?)null;
            // Issue 813: bot handoffs waiting to be claimed, for Support and Admin (the Bot conversations queue, D510).
            var botHandoffs = administration || support ? await BotHandoffEndpoints.WaitingAsync(accounts.Db!, current.Account.Id, clock.GetUtcNow(), token) : (int?)null;
            // Issue 889: social links needing a person, per view, for those who may open the queue (Support or Admin, D539).
            var socialLinks = administration || support
                ? await SocialLinkEndpoints.CountsAsync(accounts.Db!, current.Account.Id, SocialLinkEndpoints.ReviewDays(configuration), clock.GetUtcNow(), token) : null;
            // Issue 839 (D543): "something felt off" answers waiting for Trust & Safety (Meet-up feedback), a count only.
            var meetupFeedback = administration || support ? await Connections.MeetupFeedbackEndpoints.WaitingAsync(accounts.Db!, current.Account.Id, token) : (int?)null;
            return business || administration || support || legal || billing
                ? Results.Ok(new StaffWorkspace(business, administration || support, administration, legal, current.IsRootAdmin, current.Account.Id, dobReviews, escalations,
                    photoVerified, nameReviews, botHandoffs, socialLinks, meetupFeedback, billing)) : Results.Forbid();
        });

        admin.MapPost("/invitations", async (InvitationRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            if (!Enum.TryParse<AccountRole>(request.Role, ignoreCase: true, out var role) || !Enum.IsDefined(role)
                || !InvitationPolicy.IsValidRequest(role, request.Email, request.VenueId))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Invitation needs an email, an invitable role and a venue only for venue partners.");
            // D189: only the root admin appoints a security / legal officer, so no admin can give themselves evidence access. D567: the same for Billing.
            if (StaffManagementPolicy.RootOnly(role) && !current!.IsRootAdmin) return Results.Forbid();
            var now = clock.GetUtcNow();
            var invitation = new Invitation
            {
                Id = Guid.NewGuid(), Realm = InvitationPolicy.RealmFor(role), Email = EmailAddress.Normalise(request.Email)!,
                Role = role, VenueId = request.VenueId, CreatedAt = now, CreatedBy = current!.Account!.Id,
                ExpiresAt = now + InvitationPolicy.Lifetime,
            };
            var db = accounts.Db!;
            db.Invitations.Add(invitation);
            Audit.Record(db, now, current.Account.Id, "account", "invitation.created", "invitation", invitation.Id.ToString(), role.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return Results.Created($"/api/admin/invitations/{invitation.Id}", View(invitation, now));
        });

        admin.MapGet("/invitations", async (ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (_, denied) = await StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var now = clock.GetUtcNow();
            var list = await accounts.Db!.Invitations.OrderByDescending(i => i.CreatedAt).Take(200).ToListAsync(cancellationToken);
            return Results.Ok(list.Select(i => View(i, now)).ToList());
        });

        admin.MapDelete("/invitations/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var invitation = await db.Invitations.FindAsync([id], cancellationToken);
            if (invitation is null) return Results.NotFound();
            if (invitation.RevokedAt is null && invitation.AcceptedAt is null)
            {
                var now = clock.GetUtcNow();
                invitation.RevokedAt = now;
                Audit.Record(db, now, current!.Account!.Id, "account", "invitation.revoked", "invitation", id.ToString());
                await db.SaveChangesAsync(cancellationToken);
            }
            return Results.NoContent();
        });

        // Private beta enrolment (D62): admins add, list and revoke pre-authorised addresses.
        admin.MapPost("/beta", async (BetaEnrolmentRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var (result, enrolment) = await BetaEnrolments.AddAsync(accounts.Db!, request.Email, current!.Account!.Id, clock.GetUtcNow(), cancellationToken,queueInvitation:accounts.Services.GetRequiredService<IConfiguration>().GetValue("Beta:Invitations:Enabled",false));
            return result switch
            {
                BetaEnrolments.AddResult.InvalidEmail => Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Enrolment needs a full email address."),
                BetaEnrolments.AddResult.AlreadyEnrolled => Results.Ok(BetaEnrolments.View(enrolment!)),
                _ => Results.Created($"/api/admin/beta/{enrolment!.Id}", BetaEnrolments.View(enrolment)),
            };
        });

        admin.MapGet("/beta", async (ClaimsPrincipal user, AccountResolver accounts, HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl="no-store";
            var (_, denied) = await StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var list = await accounts.Db!.BetaEnrolments.OrderByDescending(e => e.CreatedAt).Take(1000).ToListAsync(cancellationToken);
            return Results.Ok(list.Select(BetaEnrolments.View).ToList());
        });

        admin.MapGet("/beta/search",async(string? q,string? state,string? sort,DateOnly? from,DateOnly? to,int? page,int? size,
            ClaimsPrincipal user,AccountResolver accounts,HttpContext context,CancellationToken token)=>
        {
            context.Response.Headers.CacheControl="no-store";
            var(_,denied)=await StaffAsync(user,accounts,AccountRole.Admin,token);
            if(denied is not null)return denied;
            var result=await BetaEnrolments.SearchAsync(accounts.Db!,q,state,sort,from,to,page??1,size??25,token);
            return result is null?Problem(StatusCodes.Status400BadRequest,ProblemCodes.InvalidRequest,"Check the search filters and date range."):Results.Ok(result);
        });

        admin.MapDelete("/beta/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var enrolment = await accounts.Db!.BetaEnrolments.FindAsync([id], cancellationToken);
            if (enrolment is null) return Results.NotFound();
            await BetaEnrolments.RevokeAsync(accounts.Db, enrolment, current!.Account!.Id, clock.GetUtcNow(), cancellationToken);
            return Results.NoContent();
        });

        // #384 (D381): send (or send again) the invitation email for a pending enrolment. Explicit confirmation; never for
        // revoked or activated rows, and refused while invitation email is switched off so Admin never implies a send.
        admin.MapPost("/beta/{id:guid}/invitation",async(Guid id,BetaInvitationRequest request,ClaimsPrincipal user,AccountResolver accounts,TimeProvider clock,CancellationToken token)=>
        {
            var(current,denied)=await StaffAsync(user,accounts,AccountRole.Admin,token);if(denied is not null)return denied;
            if(!accounts.Services.GetRequiredService<IConfiguration>().GetValue("Beta:Invitations:Enabled",false))
                return Problem(StatusCodes.Status409Conflict,"invitations-off","Invitation email is switched off on this server.");
            var result=await BetaEnrolments.QueueInvitationAsync(accounts.Db!,id,request.Confirm,current!.Account!.Id,clock.GetUtcNow(),token);
            return result switch
            {
                BetaEnrolments.InvitationResult.Queued=>Results.Ok(BetaEnrolments.View(await accounts.Db!.BetaEnrolments.AsNoTracking().SingleAsync(e=>e.Id==id,token))),
                BetaEnrolments.InvitationResult.Invalid=>Problem(StatusCodes.Status400BadRequest,ProblemCodes.InvalidRequest,"Confirm the invitation email first."),
                BetaEnrolments.InvitationResult.NotFound=>Results.NotFound(),
                BetaEnrolments.InvitationResult.NotPending=>Problem(StatusCodes.Status409Conflict,"enrolment-not-pending","Only a pending enrolment can be sent an invitation."),
                _=>Problem(StatusCodes.Status409Conflict,"invitation-in-progress","An invitation email is already queued or sending."),
            };
        });

        admin.MapPut("/beta/{id:guid}/ios-distribution",async(Guid id,IosDistributionUpdate update,ClaimsPrincipal user,AccountResolver accounts,TimeProvider clock,CancellationToken token)=>
        {
            var(current,denied)=await StaffAsync(user,accounts,AccountRole.Admin,token);if(denied is not null)return denied;
            if(!current!.RecentlyAuthenticated(clock.GetUtcNow()))return Problem(403,ProblemCodes.StaleSession,"Sign in again before recording distribution work.");
            var(result,row)=await BetaEnrolments.RecordIosAsync(accounts.Db!,id,update,current.Account!.Id,clock.GetUtcNow(),token);
            return result switch
            {
                BetaEnrolments.IosUpdateResult.Invalid=>Problem(400,ProblemCodes.InvalidRequest,"Confirm a supported staff-recorded state and current revision."),
                BetaEnrolments.IosUpdateResult.NotFound=>Results.NotFound(),
                BetaEnrolments.IosUpdateResult.Conflict=>Problem(409,ProblemCodes.RecordChanged,"This enrolment changed. Reload before recording another status."),
                _=>Results.Ok(BetaEnrolments.View(row!)),
            };
        });

        // Founding membership (D63/D65/D130). #665 (D471): an Admin grants or removes it from the account's Verification section
        // with a written reason, after a fresh sign-in (as staff badge overrides); the MFA elevation middleware also applies.
        admin.MapPost("/accounts/{id:guid}/founder", async (Guid id, FoundingMemberRequest request, ClaimsPrincipal user, AccountResolver accounts, Founders founders,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var now = clock.GetUtcNow();
            if (FoundingReason.Normalise(request.Reason) is null)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, $"Write a reason of {FoundingReason.Min} to {FoundingReason.Max} characters.");
            if (!current!.RecentlyAuthenticated(now)) return Problem(StatusCodes.Status403Forbidden, ProblemCodes.StaleSession, "Sign in again to do this.");
            var change = await founders.ChangeByStaffAsync(id, request.Grant, request.Reason, current.Account!.Id, AccountControlEndpoints.ActingRole(current), now, cancellationToken);
            var view = new FoundingMemberView(change.Founding, change.Place, change.Outcome is not FoundingChangeOutcome.Unchanged, change.EmailSent);
            return change.Outcome switch
            {
                FoundingChangeOutcome.Granted => Results.Created($"/api/admin/founder-tokens?place={change.Place}", view),
                FoundingChangeOutcome.Reinstated or FoundingChangeOutcome.Removed or FoundingChangeOutcome.Unchanged => Results.Ok(view),
                FoundingChangeOutcome.Forbidden => Results.Forbid(),
                FoundingChangeOutcome.InvalidReason => Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, $"Write a reason of {FoundingReason.Min} to {FoundingReason.Max} characters."),
                FoundingChangeOutcome.NotFound => Results.NotFound(),
                FoundingChangeOutcome.NotMember => Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "Only member accounts can be founding members."),
                FoundingChangeOutcome.Conflict => StaffAccessEndpoints.Conflict(),
                FoundingChangeOutcome.Bot => Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "An official bot can't be a founding member."),
                FoundingChangeOutcome.NotEligible => Problem(StatusCodes.Status409Conflict, ProblemCodes.FounderNotEligible, "Founding places need ID or Photo verification first."),
                FoundingChangeOutcome.PlacesFull => Problem(StatusCodes.Status409Conflict, ProblemCodes.FounderPlacesFull, "All founding places are taken."),
                FoundingChangeOutcome.NoVerifiedEmail => Problem(StatusCodes.Status422UnprocessableEntity, ProblemCodes.NoVerifiedEmail, "The account has no verified email."),
                _ => Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.NotConfigured, "Founder tokens are not configured."),
            };
        });

        admin.MapPost("/accounts/{id:guid}/founder/resend", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, Founders founders, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (_, denied) = await StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var account = await db.Accounts.FindAsync([id], cancellationToken);
            var profile = await db.MemberProfiles.FindAsync([id], cancellationToken);
            if (account is null || profile is null) return Results.NotFound();
            var sent = await founders.ResendAsync(account, profile, clock.GetUtcNow(), cancellationToken);
            return sent is null ? Results.NotFound() : Results.Ok(new FounderGrantView(profile.FounderPlace!.Value, sent.Value));
        });

        admin.MapGet("/founder-tokens", async (int place, ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken) =>
        {
            var (_, denied) = await StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var tokens = await accounts.Db!.FounderTokens.Where(t => t.Place == place).OrderBy(t => t.IssuedAt).ToListAsync(cancellationToken);
            return Results.Ok(tokens.Select(View).ToList());
        });

        // Admins can invalidate or delete a founder token (D65); neither changes a live account's status.
        admin.MapPost("/founder-tokens/{id:guid}/invalidate", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var token = await db.FounderTokens.FindAsync([id], cancellationToken);
            if (token is null) return Results.NotFound();
            if (token.Status == FounderTokenStatus.Valid)
            {
                var now = clock.GetUtcNow();
                (token.Status, token.InvalidatedAt, token.InvalidatedReason) = (FounderTokenStatus.Invalidated, now, "admin");
                Audit.Record(db, now, current!.Account!.Id, "account", "founder-token.invalidated", "founder-token", id.ToString());
                await db.SaveChangesAsync(cancellationToken);
            }
            return Results.NoContent();
        });

        admin.MapDelete("/founder-tokens/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var token = await db.FounderTokens.FindAsync([id], cancellationToken);
            if (token is null) return Results.NotFound();
            // D195 (procedure §7): a legal hold blocks admin deletion too, and an unreadable hold status refuses (fail closed).
            var owner = await db.MemberProfiles.Where(p => p.FounderPlace == token.Place).Select(p => (Guid?)p.AccountId).FirstOrDefaultAsync(cancellationToken);
            if (owner is { } ownerId && await accounts.Services.GetRequiredService<Swoovr.Api.Evidence.EvidencePreservation>().HeldAsync(ownerId, cancellationToken) is not false)
                return Problem(StatusCodes.Status409Conflict, ProblemCodes.HeldByLegalHold, "A legal hold covers this account, so its records can't be deleted now.");
            db.FounderTokens.Remove(token);
            Audit.Record(db, clock.GetUtcNow(), current!.Account!.Id, "account", "founder-token.deleted", "founder-token", id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        // Support needs to find an account from the address a member gives them. Exact match on
        // the normalised verified email only; the search is audited without the address.
        admin.MapGet("/accounts", async (string? email, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            if (EmailAddress.Normalise(email) is not { } normalised)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Search needs a full email address.");
            var db = accounts.Db!;
            var found = await db.Accounts.Where(a => a.Email == normalised)
                .GroupJoin(db.MemberProfiles, a => a.Id, p => p.AccountId, (a, p) => new { a, p })
                .SelectMany(x => x.p.DefaultIfEmpty(), (x, p) => new { x.a, p }).Take(10).ToListAsync(cancellationToken);
            Audit.Record(db, clock.GetUtcNow(), current!.Account!.Id, "account", "account.searched", null, null, $"results:{found.Count}");
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(found.Select(x => new AccountView(x.a.Id, Wire(x.a.Realm), Wire(x.a.Status), x.a.StatusReason,
                x.p is null ? null : Wire(x.p.AgeStatus), x.a.CreatedAt,x.a.RegisteredNamesConfirmedAt is null?null:string.Join(" ",new[]{x.a.RegisteredFirstName,x.a.RegisteredLastName}.Where(n=>!string.IsNullOrWhiteSpace(n))))).ToList());
        });

        // D307 (Q110): search by mobile (optional +, spaces ignored), email (lower-cased) or registered first/last name, where
        // `%` is the only wildcard and other pattern characters are literal. Empty or wildcard-only searches are refused.
        // D365 (issue 331): `%` searches also match email addresses.
        // Same Support permission as the exact email lookup; audited with the kind and result count, never the value.
        admin.MapGet("/accounts/search", async (string? q, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var query = AccountSearch.Parse(q);
            if (query is null) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Enter an account ID, mobile number, email address or name.");
            var db = accounts.Db!;
            var source = from a in db.Accounts
                         join p in db.MemberProfiles on a.Id equals p.AccountId into profiles from p in profiles.DefaultIfEmpty()
                         join m in db.MemberPhones on a.Id equals m.AccountId into phones from m in phones.DefaultIfEmpty()
                         select new { a, p, m };
            // D365 (issue 331): a `%` search also looks in email addresses (stored lower-case); exact searches are unchanged.
            var emailPattern = AccountSearch.EmailPattern(query);
            // Issue 411: an account id is an exact match on the id.
            var accountId = query.Kind == "id" ? Guid.Parse(query.Value) : Guid.Empty;
            source = query.Kind switch
            {
                "id" => source.Where(x => x.a.Id == accountId),
                "phone" => source.Where(x => x.m != null && x.m.Number == query.Value),
                "email" when query.Wildcard => source.Where(x => x.a.Email != null && EF.Functions.ILike(x.a.Email, emailPattern, "\\")),
                "email" => source.Where(x => x.a.Email == query.Value),
                _ when query.Wildcard => source.Where(x => (x.a.RegisteredFirstName != null && EF.Functions.ILike(x.a.RegisteredFirstName, query.Value, "\\"))
                    || (x.a.RegisteredLastName != null && EF.Functions.ILike(x.a.RegisteredLastName, query.Value, "\\"))
                    || (x.a.Email != null && EF.Functions.ILike(x.a.Email, emailPattern, "\\"))),
                _ => source.Where(x => (x.a.RegisteredFirstName != null && EF.Functions.ILike(x.a.RegisteredFirstName, query.Value, "\\"))
                    || (x.a.RegisteredLastName != null && EF.Functions.ILike(x.a.RegisteredLastName, query.Value, "\\"))),
            };
            var total = await source.CountAsync(cancellationToken);
            var rows = await source.OrderBy(x => x.a.RegisteredLastName).ThenBy(x => x.a.RegisteredFirstName).ThenBy(x => x.a.Id).Take(50).ToListAsync(cancellationToken);
            var cityIds = rows.Where(x => x.p?.HomeGeoNameId != null).Select(x => x.p!.HomeGeoNameId!.Value).Distinct().ToList();
            var cities = await db.GeoCities.Where(c => cityIds.Contains(c.GeoNameId)).ToDictionaryAsync(c => c.GeoNameId, c => c.Name, cancellationToken);
            var now = clock.GetUtcNow(); var today = DateOnly.FromDateTime(now.UtcDateTime);
            Audit.Record(db, now, current!.Account!.Id, "account", "account.searched", null, null, $"kind:{query.Kind} results:{total}");
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new AccountSearchResult(query.Kind, rows.Select(x => new AccountSearchHit(x.a.Id, Wire(x.a.Realm), x.a.RegisteredFirstName, x.a.RegisteredLastName,
                x.p is null ? null : AgePolicy.CurrentAge(x.p, today), x.p?.HomeGeoNameId is { } city ? cities.GetValueOrDefault(city) : null,
                x.p?.IdStatus == VerificationStatus.Verified, x.a.Email, x.m?.Number, Wire(x.a.Status), x.p?.DisplayName)).ToList(), total));
        });

        // D40: support or an admin can confirm a member is an adult. This also lifts an
        // under-18 lock, so it needs a recent sign-in (D481: 2 hours for Admin and Trust & Safety, 4 hours for Support).
        admin.MapPost("/accounts/{id:guid}/adult-override", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var now = clock.GetUtcNow();
            if (!current!.RecentlyAuthenticated(now))
                return Problem(StatusCodes.Status403Forbidden, ProblemCodes.StaleSession, "Sign in again to do this.");
            var db = accounts.Db!;
            var account = await db.Accounts.FindAsync([id], cancellationToken);
            var profile = await db.MemberProfiles.FindAsync([id], cancellationToken);
            if (account is null || profile is null) return Results.NotFound();
            profile.AgeStatus = AgeStatus.AdultOverride;
            profile.AgeStatusAt = now;
            if (account.Status == AccountStatus.Locked && account.StatusReason == "underage")
                (account.Status, account.StatusReason) = (AccountStatus.Active, null);
            Audit.Record(db, now, current.Account!.Id, "account", "age.adult-override", "account", id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        // Q11 (D108): official bots are classified by an admin, never self-declared, and appear only in the modes an
        // admin authorised for each bot. Staff affiliation is a revocable credential on an ordinary member account; it
        // grants no role. All three are audited with ids and machine values only.
        // D483: each bot route also needs a recent sign-in for a change and no conflict of interest (BotEndpoints.GateAsync).
        admin.MapPut("/accounts/{id:guid}/bot", async (Guid id, BotClassificationRequest request, ClaimsPrincipal user, AccountResolver accounts,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await BotEndpoints.GateAsync(user, accounts, id, true, clock, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var profile = await db.MemberProfiles.FindAsync([id], cancellationToken);
            if (profile is null) return Results.NotFound();
            if (profile.Bot && !request.Bot && await db.Accounts.FindAsync([id], cancellationToken) is { } created && BotProfiles.WithoutSignIn(created))
                return Problem(StatusCodes.Status409Conflict, ProblemCodes.BotProfileWithoutSignIn, "A bot profile created without sign-in stays a bot.");
            if (profile.Bot != request.Bot)
            {
                var now = clock.GetUtcNow();
                profile.Bot = request.Bot;
                // A bot is never staff; losing bot status removes every mode authorisation and market assignment (D125).
                if (request.Bot && profile.Employee)
                {
                    profile.Employee = false;
                    Audit.Record(db, now, current!.Account!.Id, "account", "staff.revoked", "account", id.ToString(), "bot");
                }
                if (!request.Bot)
                {
                    db.BotModeAuthorisations.RemoveRange(await db.BotModeAuthorisations.Where(b => b.AccountId == id).ToListAsync(cancellationToken));
                    db.BotMarkets.RemoveRange(await db.BotMarkets.Where(b => b.AccountId == id).ToListAsync(cancellationToken));
                    // D494 (issue 735): a member is never welcomed by a former bot.
                    profile.BotWelcome = null;
                }
                Audit.Record(db, now, current!.Account!.Id, "account", request.Bot ? "bot.classified" : "bot.declassified", "account", id.ToString());
                await db.SaveChangesAsync(cancellationToken);
            }
            return Results.NoContent();
        });

        admin.MapGet("/accounts/{id:guid}/bot-modes", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (_, denied) = await BotEndpoints.GateAsync(user, accounts, id, false, clock, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            if (await db.MemberProfiles.FindAsync([id], cancellationToken) is not { Bot: true })
                return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotABot, "That account isn't an official bot.");
            return Results.Ok(new BotModesView(await db.BotModeAuthorisations.Where(b => b.AccountId == id).OrderBy(b => b.ModeId).Select(b => b.ModeId).ToListAsync(cancellationToken)));
        });

        admin.MapPut("/accounts/{id:guid}/bot-modes", async (Guid id, BotModesRequest request, ClaimsPrincipal user, AccountResolver accounts,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await BotEndpoints.GateAsync(user, accounts, id, true, clock, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            if (await db.MemberProfiles.FindAsync([id], cancellationToken) is not { Bot: true })
                return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotABot, "That account isn't an official bot.");
            var known = await db.ConnectionModes.Select(m => m.Id).ToListAsync(cancellationToken);
            var wanted = (request.Modes ?? []).Distinct().ToList();
            if (wanted.Count > known.Count || wanted.Any(m => !known.Contains(m)))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.UnknownMode, "Authorise only the four connection modes.");
            var now = clock.GetUtcNow();
            var existing = await db.BotModeAuthorisations.Where(b => b.AccountId == id).ToListAsync(cancellationToken);
            db.BotModeAuthorisations.RemoveRange(existing.Where(b => !wanted.Contains(b.ModeId)));
            db.BotModeAuthorisations.AddRange(wanted.Where(m => existing.All(b => b.ModeId != m))
                .Select(m => new BotModeAuthorisation { AccountId = id, ModeId = m, AuthorisedAt = now, AuthorisedBy = current!.Account!.Id }));
            if (await db.Accounts.FindAsync([id], cancellationToken) is { } account && BotProfiles.WithoutSignIn(account))
                await BotEndpoints.FollowAuthorisationAsync(db, id, wanted, now, cancellationToken);
            Audit.Record(db, now, current!.Account!.Id, "account", "bot.modes-authorised", "account", id.ToString(), string.Join(",", wanted.Order()));
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new BotModesView(wanted.Order().ToList()));
        });

        admin.MapPut("/accounts/{id:guid}/staff-affiliation", async (Guid id, StaffAffiliationRequest request, ClaimsPrincipal user, AccountResolver accounts,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, id, cancellationToken);
            var profile = await db.MemberProfiles.FindAsync([id], cancellationToken);
            if (profile is null) return Results.NotFound();
            if (request.ReasonCode is not null && !AccountReasons.Valid(request.Active ? AccountReasons.StaffOn : AccountReasons.StaffOff, request.ReasonCode))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Choose a listed reason.");
            if (request.Active && profile.Bot)
                return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "An official bot can't hold a staff affiliation.");
            if (profile.Employee != request.Active)
            {
                profile.Employee = request.Active;
                // Revoking the badge leaves the member account and every other credential as they were (Q11 rule 44).
                Audit.Record(db, clock.GetUtcNow(), current!.Account!.Id, "account", request.Active ? "staff.affiliated" : "staff.revoked", "account", id.ToString(),
                    AccountReasons.Valid(request.Active ? AccountReasons.StaffOn : AccountReasons.StaffOff, request.ReasonCode) ? request.ReasonCode : null);
                await db.SaveChangesAsync(cancellationToken);
            }
            return Results.NoContent();
        });
    }

    /// <summary>
    /// The caller in a staff area. Admin routes need the admin area; Support routes accept
    /// either support or admin, because an admin may do anything support can.
    /// </summary>
    public static async Task<(CurrentAccount? Current, IResult? Denied)> StaffAsync(ClaimsPrincipal user, AccountResolver accounts,
        AccountRole area, CancellationToken cancellationToken)
    {
        var current = await accounts.ResolveAsync(user, cancellationToken);
        if (current is null) return (null, Results.Unauthorized());
        if (current.Account is null)
            return (null, Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.PersistenceUnavailable, "Accounts are not available."));
        var allowed = current.Allows(AccountRole.Admin) || area == AccountRole.Support && current.Allows(AccountRole.Support);
        return allowed ? (current, null) : (null, Results.Forbid());
    }

    private static FounderTokenView View(FounderToken t) => new(t.Id, t.Place, t.SecretVersion, Wire(t.Status), t.IssuedAt, t.InvalidatedAt, t.InvalidatedReason);

    private static InvitationView View(Invitation i, DateTimeOffset now) => new(i.Id, i.Email, Wire(i.Realm), Wire(i.Role), i.VenueId,
        i.CreatedAt, i.ExpiresAt,
        i.RevokedAt is not null ? "revoked" : i.AcceptedAt is not null ? "accepted" : now >= i.ExpiresAt ? "expired" : "pending");
}
