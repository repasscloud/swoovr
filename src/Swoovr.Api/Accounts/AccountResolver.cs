using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Auth;
using Swoovr.Api.Retention;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Accounts;

/// <summary>
/// The caller as the API sees it: validated token facts plus the application account they
/// map to. Account is null only when no database is configured. VerifiedEmail is the
/// accepted verified application email; a refused token email cannot replace it. Beta is the private beta
/// gate (D62); the member area needs it to allow access.
/// </summary>
public sealed record CurrentAccount(
    ValidatedSessionFacts Facts,
    SessionEvidence Evidence,
    string? VerifiedEmail,
    Account? Account,
    IReadOnlyList<RoleGrant> Roles,
    MemberProfile? Profile,
    BetaAccess Beta)
{
    /// <summary>
    /// The trusted snapshot for one area. Roles come only from application records: the
    /// member role is implicit for a members-realm account, staff and venue roles need a
    /// grant, and the root-admin flag counts only in the staff realm.
    /// </summary>
    public AccessSession SessionFor(AccountRole area)
    {
        var holds = area == AccountRole.Member
            ? Facts.Realm == AccountRealm.Members
            : Roles.Any(r => r.Role == area) || area == AccountRole.Admin && IsRootAdmin
                // D322: Trust & Safety has every Support capability.
                || area == AccountRole.Support && Roles.Any(r => r.Role == AccountRole.TrustSafety);
        var venues = Roles.Where(r => r.Role == AccountRole.VenuePartner && r.VenueId is not null).Select(r => r.VenueId!.Value).ToHashSet();
        // Without a database there are no grants, so only the implicit member role can exist.
        var active = Account is null ? true : Account.Status == AccountStatus.Active && (area == AccountRole.Member || !Account.MfaResetPending);
        return new AccessSession(holds ? area : AccountRole.Unknown, Facts.Realm, Evidence.Method, Evidence.MultiFactor && (!IsRootAdmin || Facts.AuthenticationMethods.Contains(SessionEvidencePolicy.OneTimePassword)),
            Facts.EmailVerified, Evidence.IsFresh, active, IsRootAdmin, venues);
    }

    public bool IsRootAdmin => Account is { IsRootAdmin: true } && Facts.Realm == AccountRealm.Staff;

    /// <summary>What the member's live sanctions mean right now (D133); filled in by the member gate.</summary>
    public Enforcement Enforcement { get; init; } = Enforcement.None;

    /// <summary>The staff role this caller acts with in moderation: the highest of Admin, Trust & Safety and Support (D322).</summary>
    public AccountRole StaffRole => Allows(AccountRole.Admin) ? AccountRole.Admin : Allows(AccountRole.TrustSafety) ? AccountRole.TrustSafety
        : Allows(AccountRole.Support) ? AccountRole.Support : AccountRole.Unknown;

    /// <summary>D136: local fictional password staff are allowed (Development with Staff:LocalPasswords only).</summary>
    public bool LocalPasswordStaff { get; init; }

    /// <summary>A contact-adoption warning, never an account ban or disclosure of a case/matching person.</summary>
    public string? EmailChangeProblem { get; init; }

    public bool Allows(AccountRole area) => new AccountAccessPolicy(LocalPasswordStaff).Allows(SessionFor(area), area)
        && (area != AccountRole.Member || BetaAccessPolicy.Allows(Beta));

    /// <summary>#797 (D567): the Billing area plus every permission asked for. <see cref="BillingPermission.None"/> asks to read only.</summary>
    public bool AllowsBilling(BillingPermission needed) => Allows(AccountRole.Billing)
        && (Roles.FirstOrDefault(r => r.Role == AccountRole.Billing)?.BillingPermissions ?? BillingPermission.None).HasFlag(needed);

    /// <summary>The session evidence limit (<see cref="SessionEvidenceOptions.MaxAge"/>); the resolver sets the configured one.</summary>
    public TimeSpan SessionMaxAge { get; init; } = TimeSpan.FromHours(12);

    /// <summary>
    /// The staff roles this account holds in the staff realm (grants, plus Admin for the root admin). Held, not only
    /// usable in this session, so the recent sign-in window is the strictest that applies to the account (D481).
    /// </summary>
    public IReadOnlyList<AccountRole> HeldStaffRoles => Facts.Realm != AccountRealm.Staff ? []
        : Roles.Select(r => r.Role).Append(IsRootAdmin ? AccountRole.Admin : AccountRole.Unknown)
            .Where(r => RecentSignInPolicy.RoleWindow(r) is not null).Distinct().ToList();

    /// <summary>D481 (#691): 2 hours for Admin, Legal and Trust &amp; Safety, 4 hours for Support; the shortest of the roles held.</summary>
    public TimeSpan RecentSignInWindow => RecentSignInPolicy.Window(HeldStaffRoles, SessionMaxAge);

    /// <summary>Sensitive staff actions need a sign-in within <see cref="RecentSignInWindow"/> (D481; 15 minutes without a staff role).</summary>
    public bool RecentlyAuthenticated(DateTimeOffset now) => RecentSignInPolicy.Recent(Facts.AuthenticatedAt, now, RecentSignInWindow);

    /// <summary>A narrower window set by a separate decision (D327 sensitive queues): never longer than the role window.</summary>
    public bool RecentlyAuthenticatedWithin(DateTimeOffset now, TimeSpan narrower) =>
        RecentSignInPolicy.Recent(Facts.AuthenticatedAt, now, narrower < RecentSignInWindow ? narrower : RecentSignInWindow);
}

public sealed class AccountResolver(IServiceProvider services, KeycloakOptions keycloak, SessionEvidencePolicy evidence,
    TimeProvider clock, IConfiguration configuration, IHostEnvironment environment, ILogger<AccountResolver> log)
{
    /// <summary>
    /// D148, D184 (owner, 27 October 2026): a verified mobile number is required to finish registration, so the gate is on
    /// unless `Phone:Required` is false (local test hosts only). Codes stay simulated until deployment (D183).
    /// </summary>
    public bool PolicyVersionSelected=>!string.IsNullOrWhiteSpace(configuration["Policies:RequiredVersion"]);
    public bool PhoneRequired => configuration.GetValue("Phone:Required", true);
    private bool LocalPasswordStaff => environment.IsDevelopment() && configuration.GetValue("Staff:LocalPasswords", false);
    private static readonly TimeSpan SeenInterval = TimeSpan.FromMinutes(5);
    public SwoovrDbContext? Db { get; } = services.GetService<SwoovrDbContext>();
    /// <summary>The request's services, for endpoints that need a scoped service only on some paths.</summary>
    public IServiceProvider Services => services;

    public async Task<CurrentAccount?> ResolveAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var facts = KeycloakAuthentication.Facts(user, keycloak);
        if (facts is null) return null;
        var now = clock.GetUtcNow();
        var result = evidence.Evaluate(facts, now);
        var email = facts.EmailVerified ? EmailAddress.Normalise(user.FindFirstValue("email")) : null;
        if (Db is null)
            return new(facts, result, email, null, [], null,
                BetaAccessPolicy.Evaluate(true, persistence: false, facts.Realm, Guid.Empty, facts.EmailVerified, email, [])) { SessionMaxAge = evidence.MaxAge };

        var issuer = user.FindFirstValue("iss")!;
        var emailAcceptedClock = EmailClaimPolicy.AcceptanceClock(user.FindFirstValue("iat"),now);
        var account = await Db.Accounts.SingleOrDefaultAsync(a => a.Issuer == issuer && a.Subject == facts.Subject, cancellationToken);
        if (account is null)
            account = facts.Realm == AccountRealm.Members
                ? await CreateMemberAsync(issuer,facts,email,now,emailAcceptedClock,cancellationToken)
                : await CreateAsync(issuer,facts,email,now,emailAcceptedClock,cancellationToken);
        await using var state = facts.Realm == AccountRealm.Members ? await AccountLifecycleLease.AcquireAsync(Db, account.Id, cancellationToken) : null;
        if (state is not null)
        {
            await Db.Entry(account).ReloadAsync(cancellationToken);
            if (Db.Entry(account).State == EntityState.Detached) return null;
        }
        // D170: a deleted account stays deleted. A token issued just before final deletion is still valid for a few
        // minutes; it gets the tombstone (refused everywhere), never a new profile, and the email isn't written back.
        if (account.Status == AccountStatus.Deleted)
            return new(facts, result, null, account, [], null, BetaAccess.NotRequired) { LocalPasswordStaff = LocalPasswordStaff, SessionMaxAge = evidence.MaxAge };
        // A durable retirement intent precedes remote effects. Never adopt old claims after its binding is retired.
        if (account.EmailRetiredAt is not null)
        {
            if (await Db.EmailRetirementOperations.AnyAsync(o => o.AccountId == account.Id && o.State != EmailRetirementState.Completed, cancellationToken)) return null;
            email = null;
        }
        // #88 (policy §11): a revoked staff member's sessions end; a token from a sign-in before the revocation is refused.
        if (SessionRevocationPolicy.Refuses(account.SessionsRevokedAt,facts.AuthenticatedAt,user.FindFirstValue("iat"),now)) return null;
        await using var identifierAuthority = facts.Realm == AccountRealm.Members ? await PreservationLease.SharedAsync(Db,cancellationToken) : null;
        if (facts.Realm == AccountRealm.Members && account.Email is not null && account.EmailAcceptedAt is null)
        {
            // Compatibility with legacy writers: no proven original acceptance clock. Freeze a conservative boundary
            // once; the accepted email remains usable and only a differing claim needs a newer sign-in.
            account.EmailAcceptedAt = now.AddSeconds(5);
            await Db.SaveChangesAsync(cancellationToken);
        }
        var existingProfile = facts.Realm == AccountRealm.Members ? await Db.MemberProfiles.FindAsync([account.Id],cancellationToken) : null;
        string? emailChangeProblem = null;
        if (facts.Realm == AccountRealm.Members && email is not null && (account.Email != email || existingProfile is null))
        {
            try
            {
                if (existingProfile is not null && account.Email is not null && account.Email != email)
                {
                    var latestChange = await Db.ContactHistories.Where(h => h.AccountId == account.Id && h.ContactType == ContactType.Email)
                        .MaxAsync(h => (DateTimeOffset?)h.ValidUntil,cancellationToken);
                    var acceptedAt = account.EmailAcceptedAt ?? account.CreatedAt;
                    if (latestChange > acceptedAt) acceptedAt = latestChange.Value;
                    if (!EmailClaimPolicy.CanAdopt(user.FindFirstValue("iat"),acceptedAt,now))
                        throw new IdentifierCheckException(409,"email-session-refresh-required","Sign in again before changing your Swoovr email.");
                    var historyKeys = services.GetRequiredService<ContactHistoryKeys>();
                    if (historyKeys.CurrentVersion is null || historyKeys.Lookup is null) throw BannedIdentifierRegistry.Unavailable();
                }
                await CheckEmailAsync(email,issuer,facts.Subject,account.Id,now,cancellationToken);
            }
            catch (IdentifierCheckException failure) when (existingProfile is not null && account.Email is not null)
            {
                // Authentication identifies this existing member by issuer/subject. Refuse only the new contact:
                // preserve beta, delivery address and access under the last accepted email, including quota/key failures.
                emailChangeProblem = failure.Code;
                email = account.Email;
                if (services.GetService<IHttpContextAccessor>()?.HttpContext is {} http) http.Response.Headers["Cache-Control"] = "no-store";
            }
        }
        var emailChanged = email is not null && account.Email is not null && account.Email != email;
        // D187 (policy §4): a verified email that changed (in Keycloak) goes to the encrypted contact history.
        if (emailChanged && services.GetRequiredService<ContactHistoryKeys>().Record(account.Id, ContactType.Email, account.Email!, null, now, account.Id, "changed",
            ContactChangeEvidenceFactory.Capture(account.Id,facts,result,user,services.GetRequiredService<ContactHistoryKeys>(),now,"validated-email-claim",activated:now)) is { } previous)
            Db.ContactHistories.Add(previous);
        var previousEmail = emailChanged ? account.Email : null;
        if(emailChanged)Audit.Record(Db,now,account.Id,"account","email.change-activated","account",account.Id.ToString(),"validated-claim-observed");
        var staffSignInChanged = facts.Realm == AccountRealm.Staff && (account.StaffLastSignInAt is null || facts.AuthenticatedAt > account.StaffLastSignInAt);
        if (staffSignInChanged) account.StaffLastSignInAt = facts.AuthenticatedAt;
        // #347: the staff realm is authoritative for staff names (Admin edits write Keycloak first; Entra fills them for
        // Microsoft sign-ins). Keep the directory copy in step so Admin → Staff can list and search by name.
        var staffNamesChanged = facts.Realm == AccountRealm.Staff && StaffNames.Adopt(account, user.FindFirstValue("given_name"), user.FindFirstValue("family_name"));
        if (staffSignInChanged || staffNamesChanged || email is not null && account.Email != email || now - account.LastSeenAt > SeenInterval)
        {
            if (email is not null && account.Email != email) account.EmailAcceptedAt = emailAcceptedClock;
            account.Email = email ?? account.Email;
            account.LastSeenAt = now;
            await Db.SaveChangesAsync(cancellationToken);
        }
        MemberProfile? profile = null;
        if (facts.Realm == AccountRealm.Members)
        {
            profile = existingProfile ?? await CreateProfileAsync(account.Id, facts, email, now, cancellationToken);
            // Issue 499 (D410): activity is kept only while the member shows it, at most once a minute, and never from a page's own polling.
            if (profile.ShowOnline && (profile.ActiveAt is not { } active || now - active > OnlineStatusPolicy.WriteEvery)
                && Profiles.ProfileEndpoints.OnlineStatus(configuration) && services.GetService<IHttpContextAccessor>()?.HttpContext?.Request is { } request
                && OnlineStatusPolicy.Counts(request.Method, request.Path.Value ?? "", Swoovr.Contracts.BackgroundRequest.Marked(request.Headers[Swoovr.Contracts.BackgroundRequest.Header].ToString())))
                await Db.MemberProfiles.Where(p => p.AccountId == account.Id && p.ShowOnline).ExecuteUpdateAsync(u => u.SetProperty(p => p.ActiveAt, now), cancellationToken);
            // Issue 830 (D544): the UTC day of meaningful activity (the same rule), kept only while the member shows recent
            // activity, and written at most once a day.
            var today = ActivityPolicy.Today(now);
            if (profile.ShowRecentActivity && profile.ActiveOn != today && Profiles.ProfileEndpoints.Activity(configuration)
                && services.GetService<IHttpContextAccessor>()?.HttpContext?.Request is { } activityRequest
                && OnlineStatusPolicy.Counts(activityRequest.Method, activityRequest.Path.Value ?? "", Swoovr.Contracts.BackgroundRequest.Marked(activityRequest.Headers[Swoovr.Contracts.BackgroundRequest.Header].ToString())))
                await Db.MemberProfiles.Where(p => p.AccountId == account.Id && p.ShowRecentActivity).ExecuteUpdateAsync(u => u.SetProperty(p => p.ActiveOn, today), cancellationToken);
        }
        else
        {
            await AcceptInvitationsAsync(account, facts, result, email, now, cancellationToken);
            // D363: only a Microsoft (Entra) staff sign-in carries Entra app roles; a password session never changes them.
            if (result.Method == SignInMethod.CorporateSso)
                await SyncEntraRolesAsync(account, EntraRoleSync.Parse(user.FindAll(EntraRolesClaim).Select(c => c.Value)), now, cancellationToken);
        }
        if (identifierAuthority is not null) await identifierAuthority.DisposeAsync();
        // #87 (D496, policy §4): like a mobile change (PhoneEndpoints), end every other session of the account. The presenting
        // session is kept only when it signed in within the re-authentication window, as the email step forces (max_age=0);
        // any other session that refreshed after the change and arrived first is ended along with the rest.
        if (previousEmail is not null && facts.Realm == AccountRealm.Members)
            await SignOutOtherSessionsAfterEmailChangeAsync(account, EmailChangeKeepSession(user.FindFirstValue("sid"), facts.AuthenticatedAt, now), now, cancellationToken);
        // #87 (policy §4, §14): the previous address hears that it changed, never what to.
        if (previousEmail is not null && facts.Realm == AccountRealm.Members)
            await services.GetRequiredService<Swoovr.Infrastructure.Email.IEmailSender>().SendAsync(new Swoovr.Infrastructure.Email.EmailMessage(previousEmail,
                "Your Swoovr email address was changed",
                """
                The email address on your Swoovr account was just changed, so this address won't get Swoovr emails any more.

                If this wasn't you, contact Swoovr support straight away.

                — Swoovr (RePass Cloud Pty Ltd)
                """,
                // Issue 355 layout (09-security-changed, approved), as the MFA notice: owner UAT feedback on #87, 7 December 2026.
                EmailChangedHtml(Swoovr.Infrastructure.Email.EmailBranding.Read(key => configuration[key]))), cancellationToken);
        // External mail must not hold the global preservation barrier.
        if (emailChanged && profile is { FoundingMember: true })
            await services.GetRequiredService<Founders>().ReissueForEmailChangeAsync(account,profile,now,cancellationToken);
        // Trusted Keycloak token claims are initial suggestions only. Explicit application confirmation wins forever.
        if(facts.Realm==AccountRealm.Members&&account.RegisteredNamesConfirmedAt is null)
        {
            RegisteredNamesService.SuggestFromTrustedClaims(account,user);
            await Db.SaveChangesAsync(cancellationToken);
        }
        // Untracked, so resolving again after taking a lock sees a changed Billing permission, not the copy read before it (D567).
        var roles = await Db.RoleGrants.AsNoTracking().Where(r => r.AccountId == account.Id).ToListAsync(cancellationToken);
        var beta = await BetaAsync(account, facts, email, now, cancellationToken);
        return new(facts, result, email, account, roles, profile, beta) { LocalPasswordStaff = LocalPasswordStaff, EmailChangeProblem = emailChangeProblem, SessionMaxAge = evidence.MaxAge };
    }

    /// <summary>
    /// #87 (D496): the session to keep after an email change, or null to end every session. Kept only when the token has a
    /// `sid` and its sign-in (`auth_time`) is within `Accounts:ReauthSeconds` (default 300 s, 30–900, the same rule as the
    /// other re-authenticated account actions). A session that merely refreshed after Keycloak confirmed the new address
    /// can't be told apart from the one that changed it, so it is never kept (DEFAULT, D496).
    /// </summary>
    private string? EmailChangeKeepSession(string? sessionId, DateTimeOffset authenticatedAt, DateTimeOffset now) =>
        sessionId is { Length: > 0 } && AccountDeletionPolicy.Fresh(authenticatedAt, now,
            TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("Accounts:ReauthSeconds", 300), 30, 900))) ? sessionId : null;
    /// <summary>#87 (D496): the previous address's notice in the approved 09-security-changed layout (issue 355), with the
    /// "If this wasn't you" warning box. It never names the new address.</summary>
    public static string EmailChangedHtml(Swoovr.Infrastructure.Email.EmailBranding branding) =>
        Swoovr.Infrastructure.Email.EmailHtml.Page(branding, "The email address on your Swoovr account was changed.", "Your email address was changed",
            Swoovr.Infrastructure.Email.EmailHtml.P("The email address on your Swoovr account was just changed, so this address won't get Swoovr emails any more.")
            + Swoovr.Infrastructure.Email.EmailHtml.Note("**If this wasn't you**, contact Swoovr Support straight away at swoovr.com/support.", strong: true),
            Swoovr.Infrastructure.Email.EmailHtml.MemberFooter);

    /// <summary>
    /// #87 (D496): after a confirmed email change, the same session revocation as a mobile change. With no session to keep
    /// (no `sid`, or not a fresh sign-in) every session ends, the presenting one included. Failure is logged and audited, never fatal.
    /// </summary>
    private async Task SignOutOtherSessionsAfterEmailChangeAsync(Account account, string? keepSessionId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var identity = services.GetService<IIdentityAdmin>();
        var ended = identity is not null && await identity.SignOutOtherSessionsAsync(account.Subject, keepSessionId, cancellationToken);
        if (!ended) log.LogWarning("Email change: other sessions could not be signed out.");
        Audit.Record(Db!, now, account.Id, "account", "email.change-secured", "account", account.Id.ToString(),
            !ended ? "sessions-not-ended" : keepSessionId is null ? "all-sessions-ended" : "sessions-ended");
        await Db!.SaveChangesAsync(cancellationToken);
    }

    private async Task<Account> CreateMemberAsync(string issuer,ValidatedSessionFacts facts,string? email,DateTimeOffset now,DateTimeOffset emailAcceptedClock,CancellationToken token)
    {
        await using var registration = await AccountLifecycleLease.AcquireRegistrationAsync(Db!,issuer,facts.Subject,token);
        var existing = await Db!.Accounts.SingleOrDefaultAsync(a => a.Issuer == issuer && a.Subject == facts.Subject,token);
        if (existing is not null) return existing;
        var id = Guid.NewGuid();
        await using var state = await AccountLifecycleLease.AcquireAsync(Db,id,token);
        await using var barrier = await PreservationLease.SharedAsync(Db,token);
        if (email is not null) await CheckEmailAsync(email,issuer,facts.Subject,null,now,token);
        // Keep the committed quota attempt, but never commit a partial account/profile registration.
        await using var transaction = await Db.Database.BeginTransactionAsync(token);
        await RegistrationAuthority.RequireAdoptionAsync(Db,email,token);
        var account = await CreateAsync(issuer,facts,email,now,emailAcceptedClock,token,id);
        if (account.Id != id) throw new DbUpdateConcurrencyException("Registration changed. Retry.");
        await CreateProfileAsync(id,facts,email,now,token);
        await transaction.CommitAsync(token);
        return account;
    }

    private Task CheckEmailAsync(string email,string issuer,string subject,Guid? account,DateTimeOffset now,CancellationToken token)
    {
        var context = services.GetService<IHttpContextAccessor>()?.HttpContext;
        var address = context is null ? null : PhoneEndpoints.ClientAddress(context,configuration);
        return services.GetRequiredService<BannedIdentifierRegistry>().RequireAllowedAsync(BannedIdentifierType.Email,email,
            issuer + "\0" + subject,address,account,now,token);
    }

    /// <summary>
    /// Evaluates the beta gate and, the first time a verified email matches an unbound
    /// enrolment, binds it to this account so a later email change keeps access (D62).
    /// </summary>
    private async Task<BetaAccess> BetaAsync(Account account, ValidatedSessionFacts facts, string? email, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (facts.Realm != AccountRealm.Members) return BetaAccess.NotRequired;
        var availability=await RegistrationAuthority.ReadAsync(Db!,cancellationToken);
        if(availability is null)return BetaAccess.Unavailable;
        if(!availability.BetaEnabled)return BetaAccess.NotRequired;
        var candidates = await Db!.BetaEnrolments
            .Where(e => e.RevokedAt == null && (e.AccountId == account.Id || e.AccountId == null && email != null && e.Email == email))
            .ToListAsync(cancellationToken);
        var access = BetaAccessPolicy.Evaluate(true, true, facts.Realm, account.Id, facts.EmailVerified, email, candidates);
        if (access == BetaAccess.Enrolled && candidates.All(e => e.AccountId != account.Id))
        {
            var enrolment = candidates.First(e => e.AccountId is null);
            (enrolment.AccountId, enrolment.ActivatedAt) = (account.Id, now);
            Audit.Record(Db, now, account.Id, "account", "beta.activated", "beta-enrolment", enrolment.Id.ToString());
            try { await Db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException exception)
            {
                // Another request bound it first; access is still decided by this evaluation.
                log.LogInformation(exception, "Beta activation raced.");
                Db.ChangeTracker.Clear();
            }
        }
        return availability.PublicEnabled?BetaAccess.NotRequired:access;
    }

    private async Task<Account> CreateAsync(string issuer, ValidatedSessionFacts facts, string? email, DateTimeOffset now, DateTimeOffset emailAcceptedClock, CancellationToken cancellationToken, Guid? proposedId = null)
    {
        var account = new Account
        {
            Id = proposedId ?? Guid.NewGuid(), Issuer = issuer, Subject = facts.Subject, Realm = facts.Realm, Email = email,
            EmailAcceptedAt = email is null ? null : emailAcceptedClock,
            Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now,
        };
        Db!.Accounts.Add(account);
        Audit.Record(Db, now, null, "system", "account.created", "account", account.Id.ToString(), facts.Realm.ToString());
        try { await Db.SaveChangesAsync(cancellationToken); return account; }
        catch (DbUpdateException)
        {
            // A concurrent first request created it; (issuer, subject) is unique, so read theirs.
            Db.ChangeTracker.Clear();
            return await Db.Accounts.SingleAsync(a => a.Issuer == issuer && a.Subject == facts.Subject, cancellationToken);
        }
    }

    private async Task<MemberProfile> CreateProfileAsync(Guid accountId, ValidatedSessionFacts facts, string? email, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = Db!.Database.CurrentTransaction is null
            ? await Db.Database.BeginTransactionAsync(cancellationToken) : null;
        var profile = new MemberProfile
        {
            AccountId = accountId,
            AgeStatus = facts.AdultAttestedAt is null ? AgeStatus.Unconfirmed : AgeStatus.Attested,
            AgeStatusAt = facts.AdultAttestedAt ?? now,
        };
        // D127: an age-assurance flag (or an under-18 lock) on another account with the same verified email can't be
        // escaped by registering again; the new profile starts flagged. Matching is by address only, never a merge (D38).
        if (email is not null && AgeAssurance.Inherits(await (from other in Db!.Accounts
                join p in Db.MemberProfiles on other.Id equals p.AccountId
                where other.Realm == AccountRealm.Members && other.Email == email && other.Id != accountId
                select p.AgeStatus).ToListAsync(cancellationToken)))
        {
            (profile.AgeStatus, profile.AgeStatusAt) = (AgeStatus.NeedsVerification, now);
            Audit.Record(Db, now, null, "system", "age.needs-verification", "account", accountId.ToString(), "same-email");
        }
        Db!.MemberProfiles.Add(profile);
        // Q124 A (D316): creating the account agreed to the approved terms; recorded with the profile, atomically.
        Swoovr.Api.Policies.RegistrationAgreement.Record(Db, services.GetRequiredService<Swoovr.Api.Policies.ApprovedPolicyCatalogue>(),
            services.GetRequiredService<IConfiguration>(), accountId, facts.AdultAttestedAt, now);
        try
        {
            await Db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            Db.ChangeTracker.Clear();
            var raced = await Db.MemberProfiles.SingleAsync(p => p.AccountId == accountId, cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return raced;
        }
        // Legacy flag preservation remains required until D217 backfill/workflows replace it. A flag failure must
        // abort this transaction, not be mistaken for a concurrent profile insert and silently committed.
        await services.GetRequiredService<AccountDeletion>().FlagIfReturningAsync(accountId, email, now, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return profile;
    }

    /// <summary>
    /// Binds pending venue or staff invitations for this verified email to this account, once.
    /// After acceptance the role belongs to (issuer, subject); the email is not consulted again.
    /// </summary>
    /// <summary>Keycloak access-token claim with the Entra app-role values (scripts/uat/keycloak_realms.py, D363).</summary>
    public const string EntraRolesClaim = "swoovr_entra_roles";

    private async Task SyncEntraRolesAsync(Account account, IReadOnlySet<AccountRole> entraRoles, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Cheap check first: most requests change nothing.
        var current = await Db!.RoleGrants.AsNoTracking().Where(r => r.AccountId == account.Id).ToListAsync(cancellationToken);
        if (!EntraRoleSync.Compute(current, entraRoles).Changes) return;
        await using var lifecycle = await AccountLifecycleLease.AcquireAsync(Db, account.Id, cancellationToken);
        await Db.Entry(account).ReloadAsync(cancellationToken);
        if (account.Status == AccountStatus.Deleted) return;
        current = await Db.RoleGrants.Where(r => r.AccountId == account.Id).ToListAsync(cancellationToken);
        var plan = EntraRoleSync.Compute(current, entraRoles);
        if (!plan.Changes) return;
        Db.RoleGrants.RemoveRange(plan.Remove);
        Db.RoleGrants.AddRange(plan.Add.Select(role => new RoleGrant { Id = Guid.NewGuid(), AccountId = account.Id, Role = role, GrantedAt = now, Source = RoleGrant.EntraSource }));
        account.StaffRevision++;
        Audit.Record(Db, now, account.Id, "entra", "staff.roles-synced", "account", account.Id.ToString(),
            "added:" + string.Join(',', plan.Add) + ";removed:" + string.Join(',', plan.Remove.Select(g => g.Role)));
        try { await Db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception)
        {
            log.LogWarning(exception, "Entra role sync raced; the next request retries.");
            Db.ChangeTracker.Clear();
        }
        services.GetService<Ticketing.TicketingStaffSignal>()?.Nudge();
    }

    private async Task AcceptInvitationsAsync(Account account, ValidatedSessionFacts facts, SessionEvidence result, string? email,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (email is null) return;
        await using var lifecycle = await AccountLifecycleLease.AcquireAsync(Db!, account.Id, cancellationToken);
        await Db!.Entry(account).ReloadAsync(cancellationToken);
        if (account.Status != AccountStatus.Active) return;
        var pending = await Db!.Invitations
            .Where(i => i.Realm == facts.Realm && i.Email == email && i.AcceptedAt == null && i.RevokedAt == null && i.ExpiresAt > now)
            .ToListAsync(cancellationToken);
        var accepted = false;
        foreach (var invitation in pending.Where(i => InvitationPolicy.CanAccept(i, facts.Realm, result.Method, facts.EmailVerified, email, now, LocalPasswordStaff)))
        {
            invitation.AcceptedAt = now;
            invitation.AcceptedBy = account.Id;
            if (!await Db.RoleGrants.AnyAsync(r => r.AccountId == account.Id && r.Role == invitation.Role && r.VenueId == invitation.VenueId, cancellationToken))
                Db.RoleGrants.Add(new RoleGrant { Id = Guid.NewGuid(), AccountId = account.Id, Role = invitation.Role, VenueId = invitation.VenueId, GrantedAt = now });
            Audit.Record(Db, now, account.Id, "account", "invitation.accepted", "invitation", invitation.Id.ToString(), invitation.Role.ToString());
            if (facts.Realm == AccountRealm.Staff) account.StaffRevision++;
            accepted = true;
        }
        if (!accepted) return;
        try { await Db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception)
        {
            log.LogWarning(exception, "Invitation acceptance raced; the next request retries.");
            Db.ChangeTracker.Clear();
        }
    }
}

public static class Audit
{
    public static void Record(SwoovrDbContext db, DateTimeOffset at, Guid? actor, string actorKind, string action,
        string? targetType = null, string? targetId = null, string? detail = null) =>
        db.AuditEntries.Add(new AuditEntry
        {
            At = at, ActorAccountId = actor, Actor = actorKind, Action = action,
            TargetType = targetType, TargetId = targetId, Detail = detail,
        });
}
