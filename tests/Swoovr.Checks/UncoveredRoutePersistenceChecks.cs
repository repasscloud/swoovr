using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Swoovr.Api;
using Swoovr.Api.Accounts;
using Swoovr.Api.Auth;
using Swoovr.Infrastructure.Email;
using Swoovr.Api.Connections;
using Swoovr.Api.Media;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// HTTP checks for API routes no other check reached (1 December 2026 audit): admin registration availability, the image
/// processing status and its public health probe, staff account search, the account permissions view, the account action
/// history, a member's "sign out of other devices" and the staff Google Maps place preview (D523). The routes run in an in-process host with the API's own route maps and
/// the same middleware order (authentication, authorisation, member mutation authority, MFA elevation, D322/D366), against a
/// real PostgreSQL. Callers are fictional, already validated principals; only the token validation is replaced.
/// </summary>
static class UncoveredRoutePersistenceChecks
{
    const string Scheme = "route-checks";
    const string Secret = "fictional-screening-secret-7f3a";
    const string ApiKey = "fictional-screening-api-key-91c4";

    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        await using var db = new SwoovrDbContext(options); await db.Database.MigrateAsync();
        var now = DateTimeOffset.UtcNow;
        var keycloak = new KeycloakOptions { BaseUrl = "https://routes.example.test" };
        var surname = "Routecheck" + Guid.NewGuid().ToString("N")[..8];
        Account A(AccountRealm realm, bool root = false, string? email = null) => new()
        {
            Id = Guid.NewGuid(), Realm = realm, Issuer = keycloak.Issuer(realm == AccountRealm.Staff ? keycloak.StaffRealm : keycloak.MembersRealm),
            Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active, CreatedAt = now.AddDays(-3), LastSeenAt = now, IsRootAdmin = root,
            Email = email, EmailAcceptedAt = email is null ? null : now.AddDays(-3),
        };
        var memberA = A(AccountRealm.Members, email: "fictional.routes.a." + surname.ToLowerInvariant() + "@example.test");
        memberA.RegisteredFirstName = "Fictional"; memberA.RegisteredLastName = surname; memberA.RegisteredNamesConfirmedAt = now.AddDays(-3);
        var memberB = A(AccountRealm.Members, email: "fictional.routes.b." + surname.ToLowerInvariant() + "@example.test");
        var support = A(AccountRealm.Staff); var business = A(AccountRealm.Staff); var legal = A(AccountRealm.Staff);
        var admin = A(AccountRealm.Staff); var root = A(AccountRealm.Staff, root: true, email: "fictional.root." + surname.ToLowerInvariant() + "@example.test");
        db.Accounts.AddRange(memberA, memberB, support, business, legal, admin, root);
        foreach (var m in new[] { memberA, memberB })
        {
            db.MemberProfiles.Add(new MemberProfile { AccountId = m.Id, PublicId = Guid.NewGuid(), AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1), DisplayName = "Fictional " + surname });
            db.BetaEnrolments.Add(new BetaEnrolment { Id = Guid.NewGuid(), Email = m.Email!, AccountId = m.Id, CreatedAt = now, ActivatedAt = now });
        }
        RoleGrant Grant(Account a, AccountRole role) => new() { Id = Guid.NewGuid(), AccountId = a.Id, Role = role, GrantedAt = now };
        db.RoleGrants.AddRange(Grant(support, AccountRole.Support), Grant(business, AccountRole.Business), Grant(legal, AccountRole.Legal), Grant(admin, AccountRole.Admin));
        await db.SaveChangesAsync();

        // Fictional validated principals. Staff sign in with password + OTP from the admin client; D366 counts an MFA sign-in
        // within 60 minutes as elevation, so an older (but still recent, D481) MFA sign-in is "Admin without elevation".
        ClaimsPrincipal User(Account a, DateTimeOffset signedIn, bool otp = true, string? sid = "route-check-session") => new(new ClaimsIdentity(
            new[] { new Claim("iss", a.Issuer), new Claim("sub", a.Subject), new Claim("email_verified", "true"), new Claim("auth_time", signedIn.ToUnixTimeSeconds().ToString()),
                new Claim("iat", now.ToUnixTimeSeconds().ToString()), new Claim("amr", "pwd"), new Claim("azp", a.Realm == AccountRealm.Staff ? "swoovr-admin-web" : "swoovr-web") }
            .Concat(a.Email is null ? [] : [new Claim("email", a.Email)])
            .Concat(sid is null ? [] : [new Claim("sid", sid)])
            .Concat(otp ? [new Claim("amr", "otp")] : []), Scheme));
        var principals = new Dictionary<string, ClaimsPrincipal>
        {
            ["memberA"] = User(memberA, now.AddMinutes(-5), otp: false, sid: "member-a-current"),
            ["memberA-no-sid"] = User(memberA, now.AddMinutes(-5), otp: false, sid: null),
            ["memberB"] = User(memberB, now.AddMinutes(-5), otp: false, sid: "member-b-current"),
            ["support"] = User(support, now.AddMinutes(-5)),
            ["business"] = User(business, now.AddMinutes(-5)),
            ["legal"] = User(legal, now.AddMinutes(-5)),
            ["admin"] = User(admin, now.AddMinutes(-5)),
            ["root"] = User(root, now.AddMinutes(-5)),
            ["root-unelevated"] = User(root, now.AddMinutes(-90)),
            ["admin-unelevated"] = User(admin, now.AddMinutes(-90)),
            ["root-password-only"] = User(root, now.AddMinutes(-5), otp: false),
        };
        var identity = new FakeIdentity();
        identity.Sessions[memberA.Subject] = ["member-a-current", "member-a-phone", "member-a-tablet"];
        identity.Sessions[memberB.Subject] = ["member-b-current", "member-b-laptop"];

        await using var host = await Host.StartAsync(options, keycloak, principals, identity);
        async Task<(HttpStatusCode Status, JsonElement Body, string Raw, bool NoStore)> Send(HttpMethod method, string path, string? who, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (who is not null) request.Headers.Add("X-Route-Check-User", who);
            if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await host.Http.SendAsync(request);
            var raw = await response.Content.ReadAsStringAsync();
            var json = raw.TrimStart() is ['{' or '[', ..] ? JsonDocument.Parse(raw).RootElement.Clone() : default;
            return (response.StatusCode, json, raw, response.Headers.CacheControl?.NoStore == true);
        }
        static string[] Keys(JsonElement e) => e.ValueKind == JsonValueKind.Object ? e.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray() : [];
        static bool Same(string[] keys, params string[] expected) => keys.SequenceEqual(expected.Order(StringComparer.Ordinal));

        // ---- /api/admin/registration (GET: Admin, Support, Legal; PUT: root admin, recent sign-in and MFA elevation) ----
        check("routes: registration read refuses anonymous callers", (await Send(HttpMethod.Get, "/api/admin/registration", null)).Status == HttpStatusCode.Unauthorized);
        check("routes: registration read refuses members", (await Send(HttpMethod.Get, "/api/admin/registration", "memberA")).Status == HttpStatusCode.Forbidden);
        check("routes: registration read refuses staff without Admin, Support or Legal", (await Send(HttpMethod.Get, "/api/admin/registration", "business")).Status == HttpStatusCode.Forbidden);
        var read = await Send(HttpMethod.Get, "/api/admin/registration", "support");
        check("routes: Support reads registration without the change control", read.Status == HttpStatusCode.OK && !read.Body.GetProperty("canChange").GetBoolean()
            && Same(Keys(read.Body), "betaEnabled", "publicEnabled", "revision", "state", "canChange") && read.NoStore);
        check("routes: Legal and ordinary Admin read registration without the change control",
            (await Send(HttpMethod.Get, "/api/admin/registration", "legal")) is { Status: HttpStatusCode.OK } l && !l.Body.GetProperty("canChange").GetBoolean()
            && (await Send(HttpMethod.Get, "/api/admin/registration", "admin")) is { Status: HttpStatusCode.OK } o && !o.Body.GetProperty("canChange").GetBoolean());
        var rootRead = await Send(HttpMethod.Get, "/api/admin/registration", "root");
        check("routes: the root admin's registration read offers the change control", rootRead.Status == HttpStatusCode.OK && rootRead.Body.GetProperty("canChange").GetBoolean());
        var before = (Beta: rootRead.Body.GetProperty("betaEnabled").GetBoolean(), Public: rootRead.Body.GetProperty("publicEnabled").GetBoolean(), Revision: rootRead.Body.GetProperty("revision").GetInt64());
        object Change(bool beta, bool open, long revision, bool confirm = true, string reason = "Fictional route check change.") =>
            new RegistrationAvailabilityUpdate(beta, open, revision, confirm, reason);
        int Audits() { using var fresh = new SwoovrDbContext(options); return fresh.AuditEntries.Count(e => e.Action == "registration.changed"); }
        var auditsBefore = Audits();
        check("routes: registration change refuses anonymous callers", (await Send(HttpMethod.Put, "/api/admin/registration", null, Change(true, true, before.Revision))).Status == HttpStatusCode.Unauthorized);
        check("routes: registration change refuses members", (await Send(HttpMethod.Put, "/api/admin/registration", "memberA", Change(true, true, before.Revision))).Status == HttpStatusCode.Forbidden);
        check("routes: registration change refuses Support", (await Send(HttpMethod.Put, "/api/admin/registration", "support", Change(true, true, before.Revision))).Status == HttpStatusCode.Forbidden);
        check("routes: registration change refuses an elevated Admin who is not the root admin", (await Send(HttpMethod.Put, "/api/admin/registration", "admin", Change(true, true, before.Revision))).Status == HttpStatusCode.Forbidden);
        var unelevated = await Send(HttpMethod.Put, "/api/admin/registration", "root-unelevated", Change(true, true, before.Revision));
        check("routes: registration change refuses the root admin without a current MFA elevation", unelevated.Status == HttpStatusCode.Forbidden && unelevated.Raw.Contains("mfa-elevation-required"));
        check("routes: registration change refuses the root admin signed in without MFA", (await Send(HttpMethod.Put, "/api/admin/registration", "root-password-only", Change(true, true, before.Revision))).Status == HttpStatusCode.Forbidden);
        var unconfirmed = await Send(HttpMethod.Put, "/api/admin/registration", "root", Change(true, true, before.Revision, confirm: false));
        check("routes: registration change needs explicit confirmation", unconfirmed.Status == HttpStatusCode.BadRequest && unconfirmed.Raw.Contains("confirmation-required"));
        check("routes: registration change needs a reason", (await Send(HttpMethod.Put, "/api/admin/registration", "root", Change(true, true, before.Revision, reason: "   "))).Status == HttpStatusCode.BadRequest);
        check("routes: registration change refuses an over-long reason", (await Send(HttpMethod.Put, "/api/admin/registration", "root", Change(true, true, before.Revision, reason: new string('x', 501)))).Status == HttpStatusCode.BadRequest);
        check("routes: registration change refuses a stale revision", (await Send(HttpMethod.Put, "/api/admin/registration", "root", Change(true, true, before.Revision + 7))).Status == HttpStatusCode.Conflict);
        check("routes: refused registration changes are never audited as changes and leave the policy alone", Audits() == auditsBefore
            && (await Send(HttpMethod.Get, "/api/admin/registration", "root")).Body.GetProperty("revision").GetInt64() == before.Revision);
        var changed = await Send(HttpMethod.Put, "/api/admin/registration", "root", Change(!before.Beta, before.Public, before.Revision));
        check("routes: the elevated root admin changes registration", changed.Status == HttpStatusCode.OK && changed.Body.GetProperty("revision").GetInt64() == before.Revision + 1
            && changed.Body.GetProperty("betaEnabled").GetBoolean() == !before.Beta);
        await using (var fresh = new SwoovrDbContext(options))
        {
            var entry = await fresh.AuditEntries.Where(e => e.Action == "registration.changed").OrderByDescending(e => e.Id).FirstAsync();
            check("routes: a registration change is audited once, by account id, without identity details", Audits() == auditsBefore + 1 && entry.ActorAccountId == root.Id
                && entry.TargetType == "registration-policy" && entry.TargetId == "1"
                && !(entry.Detail ?? "").Contains(root.Email!, StringComparison.OrdinalIgnoreCase) && !(entry.Detail ?? "").Contains(root.Subject, StringComparison.Ordinal));
        }
        var restored = await Send(HttpMethod.Put, "/api/admin/registration", "root", Change(before.Beta, before.Public, before.Revision + 1, reason: "Fictional route check restores the previous policy."));
        check("routes: the registration policy is restored after the check", restored.Status == HttpStatusCode.OK && restored.Body.GetProperty("betaEnabled").GetBoolean() == before.Beta);

        // ---- /api/admin/media/processing (Support and Admin) and the public /health/screening probe ----
        // The credentialed screening address and key really reach the API's screening configuration and the screener the
        // health check uses, so the leak checks below test a configured secret, not an absent one.
        var screeningOptions = host.App.Services.GetRequiredService<Swoovr.Infrastructure.Media.ScreeningOptions>();
        check("routes: the fixture's screening secret is in the API's screening options and the screener in use",
            screeningOptions.BaseUrl?.UserInfo == "screener:" + Secret && screeningOptions.ApiKey == ApiKey
            && host.App.Services.GetRequiredService<IMediaScreening>() is ReadyScreening { Options: var used } && ReferenceEquals(used, screeningOptions));
        check("routes: image processing status refuses anonymous callers", (await Send(HttpMethod.Get, "/api/admin/media/processing", null)).Status == HttpStatusCode.Unauthorized);
        check("routes: image processing status refuses members", (await Send(HttpMethod.Get, "/api/admin/media/processing", "memberA")).Status == HttpStatusCode.Forbidden);
        check("routes: image processing status refuses Business and Legal staff",
            (await Send(HttpMethod.Get, "/api/admin/media/processing", "business")).Status == HttpStatusCode.Forbidden && (await Send(HttpMethod.Get, "/api/admin/media/processing", "legal")).Status == HttpStatusCode.Forbidden);
        var supportStatus = await Send(HttpMethod.Get, "/api/admin/media/processing", "support");
        var adminStatus = await Send(HttpMethod.Get, "/api/admin/media/processing", "admin");
        check("routes: Support sees image processing without the blocked count", supportStatus.Status == HttpStatusCode.OK && supportStatus.Body.GetProperty("blocked").ValueKind == JsonValueKind.Null
            && supportStatus.Body.GetProperty("screeningReady").GetBoolean() && supportStatus.Body.GetProperty("malwareScannerReady").GetBoolean());
        check("routes: Admin sees image processing with the blocked count", adminStatus.Status == HttpStatusCode.OK && adminStatus.Body.GetProperty("blocked").ValueKind == JsonValueKind.Number);
        check("routes: image processing status is the documented shape and carries no provider secrets or addresses",
            Same(Keys(adminStatus.Body), "state", "screeningReady", "malwareScannerReady", "pending", "pendingOverHour", "stalled", "oldestPendingAt", "reasons", "passed", "review", "blocked", "since", "checkedAt", "paused", "signatures")
            && !adminStatus.Raw.Contains(Secret) && !adminStatus.Raw.Contains(ApiKey) && !adminStatus.Raw.Contains("screening.example.test") && !adminStatus.Raw.Contains("://"));
        var probe = await Send(HttpMethod.Get, "/health/screening", null);
        var probeState = probe.Body.ValueKind == JsonValueKind.Object ? probe.Body.GetProperty("status").GetString() : null;
        check("routes: the screening probe answers without signing in, 200 only when healthy", (probe.Status == HttpStatusCode.OK) == (probeState == "healthy")
            && probeState is "healthy" or "degraded" or "unavailable" && probe.NoStore);
        check("routes: the screening probe returns counts and reason codes only",
            Same(Keys(probe.Body), "status", "screening", "malware", "pending", "stalled", "paused", "pendingOverHour", "reasons")
            && probe.Body.GetProperty("reasons").EnumerateArray().All(r => Same(Keys(r), "code", "count", "stalled") && r.GetProperty("code").GetString()!.Length <= 32));
        check("routes: the screening probe never leaks provider secrets, credentialed URLs or the blocked count",
            !probe.Raw.Contains(Secret) && !probe.Raw.Contains(ApiKey) && !probe.Raw.Contains("screening.example.test") && !probe.Raw.Contains("://") && !probe.Raw.Contains("@") && !probe.Raw.Contains("blocked"));

        // ---- /api/admin/accounts/search (Support and Admin) ----
        var path = "/api/admin/accounts/search?q=" + Uri.EscapeDataString(surname);
        check("routes: account search refuses anonymous callers", (await Send(HttpMethod.Get, path, null)).Status == HttpStatusCode.Unauthorized);
        check("routes: account search refuses members", (await Send(HttpMethod.Get, path, "memberA")).Status == HttpStatusCode.Forbidden);
        check("routes: account search refuses Business and Legal staff", (await Send(HttpMethod.Get, path, "business")).Status == HttpStatusCode.Forbidden && (await Send(HttpMethod.Get, path, "legal")).Status == HttpStatusCode.Forbidden);
        check("routes: account search refuses an empty query", (await Send(HttpMethod.Get, "/api/admin/accounts/search?q=%25", "support")).Status == HttpStatusCode.BadRequest);
        var found = await Send(HttpMethod.Get, path, "support");
        var hit = found.Body.ValueKind == JsonValueKind.Object ? found.Body.GetProperty("items").EnumerateArray().FirstOrDefault() : default;
        check("routes: Support finds a member by registered name", found.Status == HttpStatusCode.OK && found.Body.GetProperty("total").GetInt32() == 1
            && hit.ValueKind == JsonValueKind.Object && hit.GetProperty("id").GetGuid() == memberA.Id && Same(Keys(found.Body), "kind", "items", "total"));
        check("routes: an account search hit is the minimal D307 shape with no restricted identity fields",
            Same(Keys(hit), "id", "kind", "firstName", "lastName", "age", "city", "idVerified", "email", "phone", "status", "displayName")
            && !found.Raw.Contains("1990-01-01") && !found.Raw.Contains(memberA.Subject) && !found.Raw.Contains("dateOfBirth", StringComparison.OrdinalIgnoreCase)
            && !found.Raw.Contains("issuer", StringComparison.OrdinalIgnoreCase));
        check("routes: Admin can search accounts too", (await Send(HttpMethod.Get, path, "admin")).Status == HttpStatusCode.OK);
        await using (var fresh = new SwoovrDbContext(options))
            check("routes: account searches are audited by kind and count, never the query",
                await fresh.AuditEntries.CountAsync(e => e.Action == "account.searched" && e.ActorAccountId == support.Id) == 1
                && !await fresh.AuditEntries.AnyAsync(e => e.Action == "account.searched" && e.Detail != null && e.Detail.Contains(surname)));

        // ---- /api/admin/accounts/{id}/permissions (any moderation role: Support, Trust & Safety, Legal, Admin) ----
        var permissions = $"/api/admin/accounts/{memberA.Id}/permissions";
        check("routes: account permissions refuse anonymous callers", (await Send(HttpMethod.Get, permissions, null)).Status == HttpStatusCode.Unauthorized);
        check("routes: account permissions refuse members", (await Send(HttpMethod.Get, permissions, "memberA")).Status == HttpStatusCode.Forbidden);
        check("routes: account permissions refuse Business staff", (await Send(HttpMethod.Get, permissions, "business")).Status == HttpStatusCode.Forbidden);
        check("routes: account permissions answer 404 for an unknown account", (await Send(HttpMethod.Get, $"/api/admin/accounts/{Guid.NewGuid()}/permissions", "support")).Status == HttpStatusCode.NotFound);
        var supportPermissions = await Send(HttpMethod.Get, permissions, "support");
        check("routes: Support's account permissions are Support's, with no Admin powers", supportPermissions.Status == HttpStatusCode.OK
            && supportPermissions.Body.GetProperty("role").GetString() == "support" && !supportPermissions.Body.GetProperty("terminate").GetBoolean()
            && !supportPermissions.Body.GetProperty("verify").GetBoolean() && !supportPermissions.Body.GetProperty("inspectMedia").GetBoolean()
            && Same(Keys(supportPermissions.Body), "role", "warn", "restrict", "maxRestrictionDays", "suspend", "terminate", "verify", "membership", "staffBadge", "lock", "legalLock", "inspectMedia", "conversations", "editLocation", "bot"));
        var legalPermissions = await Send(HttpMethod.Get, permissions, "legal");
        check("routes: Legal's account permissions take no member sanctions", legalPermissions.Status == HttpStatusCode.OK && legalPermissions.Body.GetProperty("role").GetString() == "legal"
            && !legalPermissions.Body.GetProperty("warn").GetBoolean() && !legalPermissions.Body.GetProperty("suspend").GetBoolean() && legalPermissions.Body.GetProperty("legalLock").GetBoolean());
        var adminPermissions = await Send(HttpMethod.Get, permissions, "admin");
        check("routes: Admin's account permissions include termination and verification", adminPermissions.Status == HttpStatusCode.OK && adminPermissions.Body.GetProperty("role").GetString() == "admin"
            && adminPermissions.Body.GetProperty("terminate").GetBoolean() && adminPermissions.Body.GetProperty("verify").GetBoolean());

        // ---- /api/admin/accounts/{id}/action-history (Support and Admin; preview-level, so not Legal) ----
        await using (var fresh = new SwoovrDbContext(options))
        {
            Audit.Record(fresh, now, support.Id, "account", "moderation.warn", "account", memberA.Id.ToString(), "fictional route check detail");
            await fresh.SaveChangesAsync();
        }
        var history = $"/api/admin/accounts/{memberA.Id}/action-history";
        check("routes: action history refuses anonymous callers", (await Send(HttpMethod.Get, history, null)).Status == HttpStatusCode.Unauthorized);
        check("routes: action history refuses members, including about themselves", (await Send(HttpMethod.Get, history, "memberA")).Status == HttpStatusCode.Forbidden);
        check("routes: action history refuses Business and Legal staff", (await Send(HttpMethod.Get, history, "business")).Status == HttpStatusCode.Forbidden && (await Send(HttpMethod.Get, history, "legal")).Status == HttpStatusCode.Forbidden);
        check("routes: action history refuses an invalid cursor", (await Send(HttpMethod.Get, history + "?before=0", "support")).Status == HttpStatusCode.BadRequest);
        var actions = await Send(HttpMethod.Get, history, "support");
        check("routes: action history is the minimal shape: id, time and action, never actor or detail", actions.Status == HttpStatusCode.OK
            && Same(Keys(actions.Body), "items", "nextCursor") && actions.Body.GetProperty("items").EnumerateArray().All(e => Keys(e).All(k => k is "id" or "at" or "action" or "verificationMethod"))
            && !actions.Raw.Contains("fictional route check detail") && !actions.Raw.Contains(support.Id.ToString()));
        check("routes: Admin reads action history too", (await Send(HttpMethod.Get, history, "admin")).Status == HttpStatusCode.OK);

        // ---- /api/me/sign-ins/sessions/sign-out-others (members only; the caller's other sessions only) ----
        const string others = "/api/me/sign-ins/sessions/sign-out-others";
        check("routes: sign out of other devices refuses anonymous callers", (await Send(HttpMethod.Post, others, null)).Status == HttpStatusCode.Unauthorized);
        check("routes: sign out of other devices refuses staff", (await Send(HttpMethod.Post, others, "admin")).Status == HttpStatusCode.Forbidden && identity.Ended.Count == 0);
        check("routes: sign out of other devices refuses a session it can't identify",
            (await Send(HttpMethod.Post, others, "memberA-no-sid")).Status == HttpStatusCode.Conflict && identity.Ended.Count == 0);
        var signedOut = await Send(HttpMethod.Post, others, "memberA");
        check("routes: sign out of other devices ends only the caller's other sessions", signedOut.Status == HttpStatusCode.OK
            && identity.Ended.OrderBy(e => e.Session, StringComparer.Ordinal).SequenceEqual(new[] { (memberA.Subject, "member-a-phone"), (memberA.Subject, "member-a-tablet") }));
        check("routes: sign out of other devices keeps the current session", identity.Sessions[memberA.Subject].SequenceEqual(["member-a-current"])
            && signedOut.Body.GetProperty("sessions").GetArrayLength() == 1 && signedOut.Body.GetProperty("sessions")[0].GetProperty("current").GetBoolean());
        check("routes: another member's sessions are untouched", identity.Sessions[memberB.Subject].SequenceEqual(["member-b-current", "member-b-laptop"])
            && identity.Ended.All(e => e.Subject == memberA.Subject));
        check("routes: the sign-in view never returns provider session ids", !signedOut.Raw.Contains("member-a-current") && !signedOut.Raw.Contains(memberA.Subject));
        await using (var fresh = new SwoovrDbContext(options))
            check("routes: ending other sessions is audited against the caller only",
                await fresh.AuditEntries.CountAsync(e => e.Action == "sessions.ended" && e.ActorAccountId == memberA.Id) == 1
                && !await fresh.AuditEntries.AnyAsync(e => e.Action == "sessions.ended" && e.ActorAccountId == memberB.Id));

        // ---- /api/admin/swoovr-places/google-preview (D523, issue 821: Support and Admin only; no member route; saves nothing) ----
        const string preview = "/api/admin/swoovr-places/google-preview";
        var link = new { url = "https://maps.app.goo.gl/FictionalRouteToken" };
        // The unelevated Admin call below records its own elevation-denied entry; a preview itself records nothing.
        int AuditCount() { using var fresh = new SwoovrDbContext(options); return fresh.AuditEntries.Count(e => e.Action.StartsWith("swoovr-place")); }
        var previewAuditsBefore = AuditCount();
        check("routes: Google preview refuses anonymous callers", (await Send(HttpMethod.Post, preview, null, link)).Status == HttpStatusCode.Unauthorized);
        check("routes: Google preview refuses members", (await Send(HttpMethod.Post, preview, "memberA", link)).Status == HttpStatusCode.Forbidden);
        check("routes: Google preview refuses Business and Legal staff", (await Send(HttpMethod.Post, preview, "business", link)).Status == HttpStatusCode.Forbidden
            && (await Send(HttpMethod.Post, preview, "legal", link)).Status == HttpStatusCode.Forbidden);
        check("routes: Google preview needs Admin MFA elevation like other admin posts", (await Send(HttpMethod.Post, preview, "root-unelevated", link)).Status != HttpStatusCode.OK);
        var mapsPreview = await Send(HttpMethod.Post, preview, "support", link);
        check("routes: Support gets a typed, uncached preview", mapsPreview.Status == HttpStatusCode.OK && mapsPreview.NoStore && mapsPreview.Body.GetProperty("status").GetString() == "found"
            && Same(Keys(mapsPreview.Body), "status", "message", "place", "missingFields", "warnings", "retrievedAt", "prefill", "duplicates", "linkedTo")
            && mapsPreview.Body.GetProperty("place").GetProperty("attribution").GetString() == "Google Maps" && !mapsPreview.Raw.Contains("rating", StringComparison.OrdinalIgnoreCase));
        check("routes: Admin gets the preview too", (await Send(HttpMethod.Post, preview, "admin", link)).Body.GetProperty("status").GetString() == "found");
        check("routes: Google preview refuses an unsupported link before the provider", (await Send(HttpMethod.Post, preview, "support", new { url = "https://169.254.169.254/latest" })) is { Status: HttpStatusCode.OK } bad
            && bad.Body.GetProperty("status").GetString() == "invalid-url" && bad.Body.GetProperty("place").ValueKind == JsonValueKind.Null);
        check("routes: Google preview with no body is invalid-url", (await Send(HttpMethod.Post, preview, "support", new { })).Body.GetProperty("status").GetString() == "invalid-url");
        check("routes: there is no member Google preview route", (await Send(HttpMethod.Post, "/api/swoovr-places/google-preview", "memberA", link)).Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
        check("routes: previews save nothing", AuditCount() == previewAuditsBefore && await new SwoovrDbContext(options).SwoovrPlaces.CountAsync(p => p.Name == RoutePlaces.Name) == 0);
        check("routes: the configured provider is off by default", host.App.Services.GetRequiredService<Swoovr.Infrastructure.Places.GoogleMapsOptions>().Enabled == false);

        // ---- D529 (issue 824): Admin › Places tabs, the place page and Add a place's Google Maps preview ----
        check("routes: a found preview suggests form values (D524) and lists no duplicates yet", mapsPreview.Body.GetProperty("prefill") is var pre && pre.GetProperty("name").GetString() == RoutePlaces.Name
            && pre.GetProperty("kind").GetString() == "cafe" && pre.GetProperty("kindSource").GetString() == "primary-type" && pre.GetProperty("latitude").GetDouble() == -34.9
            && pre.GetProperty("priceLevel").GetString() == "unknown" && mapsPreview.Body.GetProperty("duplicates").GetArrayLength() == 0);
        check("routes: a refused link has no suggestion", (await Send(HttpMethod.Post, preview, "support", new { url = "https://example.test/x" })).Body.GetProperty("prefill").ValueKind == JsonValueKind.Null);
        var availability = await Send(HttpMethod.Get, preview, "support");
        check("routes: Support reads whether previews can run, uncached, without calling Google", availability.Status == HttpStatusCode.OK && availability.NoStore
            && availability.Body.GetProperty("available").GetBoolean() && availability.Body.GetProperty("status").GetString() == "ready" && Same(Keys(availability.Body), "available", "status", "message", "photoImport") && !availability.Body.GetProperty("photoImport").GetBoolean());
        check("routes: members and Business staff can't read preview availability", (await Send(HttpMethod.Get, preview, "memberA")).Status == HttpStatusCode.Forbidden
            && (await Send(HttpMethod.Get, preview, "business")).Status == HttpStatusCode.Forbidden && (await Send(HttpMethod.Get, preview, null)).Status == HttpStatusCode.Unauthorized);
        // A saved place with the same name (accents aside) at the same map point: the preview warns and links to it, and Needs
        // attention lists it (no postcode, hours or time zone). The place is removed at the end, so reruns start clean.
        var twin = new SwoovrPlace { Id = Guid.NewGuid(), Name = "Fictional Route Cafe", NameKey = PlaceNames.Key("Fictional Route Cafe"), Kind = SwoovrPlaceKind.Cafe,
            AddressLine1 = "1 Fictional Rd", Suburb = "Adelaide", SuburbKey = PlaceNames.Key("Adelaide"), CountryCode = "AU", Latitude = -34.9, Longitude = 138.6,
            Status = SwoovrPlaceStatus.Listed, AddedBy = admin.Id, AddedAt = now, UpdatedBy = admin.Id, UpdatedAt = now };
        await using (var seed = new SwoovrDbContext(options)) { seed.SwoovrPlaces.Add(twin); await seed.SaveChangesAsync(); }
        try
        {
            var again = await Send(HttpMethod.Post, preview, "support", link);
            check("routes: a preview of a place Swoovr has warns with a link to it", again.Body.GetProperty("duplicates").EnumerateArray().Any(d => d.GetProperty("id").GetGuid() == twin.Id
                && d.GetProperty("status").GetString() == "listed" && d.GetProperty("address").GetString() == "1 Fictional Rd, Adelaide, Australia"));
            check("routes: the twin preview still saved nothing", await new SwoovrDbContext(options).SwoovrPlaces.CountAsync(p => p.Name == RoutePlaces.Name) == 0);
            const string places = "/api/admin/swoovr-places";
            var needs = await Send(HttpMethod.Get, places + "?view=attention&q=fictional+route+cafe", "support");
            check("routes: Needs attention lists the place with its reasons", needs.Status == HttpStatusCode.OK && needs.Body.EnumerateArray().Any(p => p.GetProperty("id").GetGuid() == twin.Id
                && p.GetProperty("attention").EnumerateArray().Select(a => a.GetString()).SequenceEqual(["incomplete-address", "no-hours", "no-time-zone"])));
            check("routes: the list filters by kind", (await Send(HttpMethod.Get, places + "?q=fictional+route+cafe&kind=cafe", "support")).Body.GetArrayLength() == 1
                && (await Send(HttpMethod.Get, places + "?q=fictional+route+cafe&kind=bar", "support")).Body.GetArrayLength() == 0);
            check("routes: the list pages with offset and limit", (await Send(HttpMethod.Get, places + "?q=fictional+route+cafe&offset=1&limit=1", "support")).Body.GetArrayLength() == 0
                && (await Send(HttpMethod.Get, places + "?q=fictional+route+cafe&offset=0&limit=1", "support")).Body.GetArrayLength() == 1);
            check("routes: the list refuses an unknown kind, view or page size", (await Send(HttpMethod.Get, places + "?kind=nightclub", "support")).Status == HttpStatusCode.BadRequest
                && (await Send(HttpMethod.Get, places + "?view=closed", "support")).Status == HttpStatusCode.BadRequest
                && (await Send(HttpMethod.Get, places + "?limit=0", "support")).Status == HttpStatusCode.BadRequest
                && (await Send(HttpMethod.Get, places + "?limit=201", "support")).Status == HttpStatusCode.BadRequest
                && (await Send(HttpMethod.Get, places + "?offset=-1", "support")).Status == HttpStatusCode.BadRequest);
            var one = await Send(HttpMethod.Get, $"{places}/{twin.Id}", "support");
            check("routes: Support opens one place, read only, with what it needs", one.Status == HttpStatusCode.OK && !one.Body.GetProperty("canEdit").GetBoolean()
                && one.Body.GetProperty("attention").GetArrayLength() == 3);
            check("routes: Admin opens it editable", (await Send(HttpMethod.Get, $"{places}/{twin.Id}", "admin")).Body.GetProperty("canEdit").GetBoolean());
            check("routes: members and Business staff can't open a place in Admin", (await Send(HttpMethod.Get, $"{places}/{twin.Id}", "memberA")).Status == HttpStatusCode.Forbidden
                && (await Send(HttpMethod.Get, $"{places}/{twin.Id}", "business")).Status == HttpStatusCode.Forbidden);
            check("routes: an unknown place is 404", (await Send(HttpMethod.Get, $"{places}/{Guid.NewGuid()}", "support")).Status == HttpStatusCode.NotFound);
            // Provenance: a save from a Google Maps prefill says so in its audit entry (no place content); anything else is refused.
            object Edit(string? source) => new SwoovrPlaceRequest("Fictional Route Cafe", "cafe", "1 Fictional Rd", null, "Adelaide", "SA", "5000", "AU", -34.9, 138.6, null, null, Source: source);
            check("routes: an unknown source is refused", (await Send(HttpMethod.Put, $"{places}/{twin.Id}", "admin", Edit("scraped"))).Status == HttpStatusCode.BadRequest);
            check("routes: a prefilled save is audited as such", (await Send(HttpMethod.Put, $"{places}/{twin.Id}", "admin", Edit(SwoovrPlaceSources.GoogleMapsPrefill))).Status == HttpStatusCode.OK
                && await new SwoovrDbContext(options).AuditEntries.AnyAsync(e => e.Action == "swoovr-place.updated" && e.TargetId == twin.Id.ToString() && e.Detail == "source=google-maps-prefill"));
            check("routes: a manual save records no source", (await Send(HttpMethod.Put, $"{places}/{twin.Id}", "admin", Edit(SwoovrPlaceSources.Manual))).Status == HttpStatusCode.OK
                && await new SwoovrDbContext(options).AuditEntries.CountAsync(e => e.Action == "swoovr-place.updated" && e.TargetId == twin.Id.ToString() && e.Detail == null) == 1);
            check("routes: with its postcode the place needs only hours and a time zone", (await Send(HttpMethod.Get, $"{places}/{twin.Id}", "support")).Body.GetProperty("attention")
                .EnumerateArray().Select(a => a.GetString()).SequenceEqual(["no-hours", "no-time-zone"]));
        }
        finally
        {
            await using var clean = new SwoovrDbContext(options);
            await clean.SwoovrPlaces.Where(p => p.Id == twin.Id).ExecuteDeleteAsync();
        }
        // PR 872 review: 60 same-name places (a chain), only the 55th in the preview's suburb and at its map point; the preview
        // still names it (the suburb and distance rule runs in the query, before any limit). Removed again afterwards.
        var chain = Enumerable.Range(1, 60).Select(i => new SwoovrPlace { Id = Guid.NewGuid(), Name = "Fictional Route Cafe", NameKey = PlaceNames.Key("Fictional Route Cafe"),
            Kind = SwoovrPlaceKind.Cafe, AddressLine1 = $"{i} Fictional Rd", Suburb = i == 55 ? "Adelaide" : $"Fictional Town {i}", SuburbKey = PlaceNames.Key(i == 55 ? "Adelaide" : $"Fictional Town {i}"),
            CountryCode = "AU", Latitude = i == 55 ? -34.9 : -30 - i * 0.1, Longitude = i == 55 ? 138.6 : 140 + i * 0.1,
            Status = SwoovrPlaceStatus.Listed, AddedBy = admin.Id, AddedAt = now.AddMinutes(-i), UpdatedBy = admin.Id, UpdatedAt = now.AddMinutes(-i) }).ToList();
        await using (var seed = new SwoovrDbContext(options)) { seed.SwoovrPlaces.AddRange(chain); await seed.SaveChangesAsync(); }
        try
        {
            var chained = await Send(HttpMethod.Post, preview, "support", link);
            check("routes: the matching branch of a 60-place chain is found (the 55th)", chained.Body.GetProperty("duplicates").EnumerateArray().Select(d => d.GetProperty("id").GetGuid())
                .SequenceEqual([chain[54].Id]));
            var chainNeeds = await Send(HttpMethod.Get, "/api/admin/swoovr-places?view=attention&q=fictional+route+cafe&limit=200", "support");
            check("routes: Needs attention compares every same-name place", chainNeeds.Body.EnumerateArray().Where(p => p.GetProperty("attention").EnumerateArray().Any(a => a.GetString() == "possible-duplicate")).Count() == 0
                && chainNeeds.Body.GetArrayLength() == 60);
        }
        finally
        {
            await using var clean = new SwoovrDbContext(options);
            var ids = chain.Select(p => p.Id).ToList();
            await clean.SwoovrPlaces.Where(p => ids.Contains(p.Id)).ExecuteDeleteAsync();
        }

        await RecheckRoutesAsync(options, check, Send, admin.Id, support.Id, now, surname);

        await OwnershipAsync(options, check, Send, admin.Id, now);
    }

    /// <summary>
    /// D531 (issue 826): place ownership routes. Support reads (no verification details); only Admin with MFA elevation
    /// assigns, transfers or revokes; Business, Legal, members and anonymous callers are refused; the list's Ownership filter
    /// and column; members' card and search never carry the owner. Fictional place and organisations, removed at the end.
    /// </summary>
    static async Task OwnershipAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check,
        Func<HttpMethod, string, string?, object?, Task<(HttpStatusCode Status, JsonElement Body, string Raw, bool NoStore)>> send, Guid adminId, DateTimeOffset now)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var place = new SwoovrPlace { Id = Guid.NewGuid(), Name = "Fictional Owned Cafe " + tag, NameKey = PlaceNames.Key("Fictional Owned Cafe " + tag), Kind = SwoovrPlaceKind.Cafe,
            AddressLine1 = "3 Fictional Rd", Suburb = "Adelaide", SuburbKey = PlaceNames.Key("Adelaide"), CountryCode = "AU", Status = SwoovrPlaceStatus.Listed,
            AddedBy = adminId, AddedAt = now, UpdatedBy = adminId, UpdatedAt = now };
        await using (var seed = new SwoovrDbContext(options)) { seed.SwoovrPlaces.Add(place); await seed.SaveChangesAsync(); }
        var (orgName, otherName) = ("Fictional Owner Group " + tag, "Fictional Second Group " + tag);
        try
        {
            const string places = "/api/admin/swoovr-places";
            var ownership = $"{places}/{place.Id}/ownership";
            var owner = $"{places}/{place.Id}/owner";
            object Assign(Guid? organisation, string? name, Guid? expected, string? reference = "Partner agreement PA-0042") => new SwoovrPlaceOwnerRequest(organisation, name, reference, expected);
            var unclaimed = await send(HttpMethod.Get, ownership, "support", null);
            check("ownership routes: Support reads an unclaimed place's ownership, read only", unclaimed.Status == HttpStatusCode.OK && unclaimed.Body.GetProperty("owner").ValueKind == JsonValueKind.Null
                && !unclaimed.Body.GetProperty("canChange").GetBoolean() && unclaimed.Body.GetProperty("claims").GetArrayLength() == 0);
            check("ownership routes: members, Business and Legal staff and anonymous callers can't read it", (await send(HttpMethod.Get, ownership, "memberA", null)).Status == HttpStatusCode.Forbidden
                && (await send(HttpMethod.Get, ownership, "business", null)).Status == HttpStatusCode.Forbidden && (await send(HttpMethod.Get, ownership, "legal", null)).Status == HttpStatusCode.Forbidden
                && (await send(HttpMethod.Get, ownership, null, null)).Status == HttpStatusCode.Unauthorized);
            check("ownership routes: Support can't assign an owner (no escalation)", (await send(HttpMethod.Put, owner, "support", Assign(null, orgName, null))).Status == HttpStatusCode.Forbidden);
            check("ownership routes: Business staff and members can't assign an owner", (await send(HttpMethod.Put, owner, "business", Assign(null, orgName, null))).Status == HttpStatusCode.Forbidden
                && (await send(HttpMethod.Put, owner, "memberA", Assign(null, orgName, null))).Status == HttpStatusCode.Forbidden
                && (await send(HttpMethod.Put, owner, null, Assign(null, orgName, null))).Status == HttpStatusCode.Unauthorized);
            var stale = await send(HttpMethod.Put, owner, "admin-unelevated", Assign(null, orgName, null));
            check("ownership routes: Admin without MFA elevation is refused", stale.Status == HttpStatusCode.Forbidden && stale.Raw.Contains("mfa-elevation-required"));
            check("ownership routes: no verification reference is refused", (await send(HttpMethod.Put, owner, "admin", Assign(null, orgName, null, reference: null))).Status == HttpStatusCode.BadRequest);
            await using (var fresh = new SwoovrDbContext(options))
                check("ownership routes: refused calls changed nothing", !await fresh.PlaceClaims.AnyAsync(c => c.PlaceId == place.Id) && !await fresh.VenueOrganisations.AnyAsync(o => o.Name == orgName));
            var assigned = await send(HttpMethod.Put, owner, "admin", Assign(null, orgName, null));
            check("ownership routes: Admin assigns a new organisation", assigned.Status == HttpStatusCode.OK && assigned.Body.GetProperty("owner").GetProperty("organisation").GetString() == orgName
                && assigned.Body.GetProperty("claims")[0].GetProperty("status").GetString() == "approved" && assigned.Body.GetProperty("partnerAccounts").GetInt32() == 0
                && assigned.Body.GetProperty("ownerPlaces").GetInt32() == 1);
            var orgId = assigned.Body.GetProperty("owner").GetProperty("organisationId").GetGuid();
            check("ownership routes: assigning again over the owner the caller didn't see is 409", (await send(HttpMethod.Put, owner, "admin", Assign(null, otherName, null))) is { Status: HttpStatusCode.Conflict } c
                && c.Raw.Contains("owner-changed"));
            var supportView = await send(HttpMethod.Get, ownership, "support", null);
            check("ownership routes: Support sees the owner and timestamps, not who verified it or the reference", supportView.Body.GetProperty("owner").GetProperty("organisationId").GetGuid() == orgId
                && supportView.Body.GetProperty("claims")[0] is var sc && sc.GetProperty("reference").ValueKind == JsonValueKind.Null && sc.GetProperty("decidedBy").ValueKind == JsonValueKind.Null
                && sc.GetProperty("decidedAt").ValueKind == JsonValueKind.String && supportView.Body.GetProperty("partnerAccounts").ValueKind == JsonValueKind.Null);
            check("ownership routes: Admin sees the reference", (await send(HttpMethod.Get, ownership, "admin", null)).Body.GetProperty("claims")[0].GetProperty("reference").GetString() == "Partner agreement PA-0042");
            // The list: Ownership column and filter.
            var q = "?q=" + Uri.EscapeDataString("fictional owned cafe " + tag);
            var row = (await send(HttpMethod.Get, places + q, "support", null)).Body[0];
            check("ownership routes: the list shows the owner and the claimed status", row.GetProperty("owner").GetProperty("organisation").GetString() == orgName && row.GetProperty("status").GetString() == "claimed"
                && row.GetProperty("pendingClaims").GetInt32() == 0);
            check("ownership routes: the Ownership filter", (await send(HttpMethod.Get, places + q + "&ownership=claimed", "support", null)).Body.GetArrayLength() == 1
                && (await send(HttpMethod.Get, places + q + "&ownership=unclaimed", "support", null)).Body.GetArrayLength() == 0
                && (await send(HttpMethod.Get, places + q + "&ownership=pending", "support", null)).Body.GetArrayLength() == 0
                && (await send(HttpMethod.Get, places + "?ownership=owned", "support", null)).Status == HttpStatusCode.BadRequest);
            check("ownership routes: the organisations list (Support reads; Business can't)", (await send(HttpMethod.Get, "/api/admin/venue-organisations?q=" + Uri.EscapeDataString(orgName), "support", null)) is { Status: HttpStatusCode.OK } orgs
                && orgs.Body.GetArrayLength() == 1 && orgs.Body[0].GetProperty("places").GetInt32() == 1 && (await send(HttpMethod.Get, "/api/admin/venue-organisations", "business", null)).Status == HttpStatusCode.Forbidden);
            // Members: no ownership route (the card and the type-ahead carry only "claimed": PlaceOwnershipPersistenceChecks and
            // the swoovr-places browser suite check them).
            check("ownership routes: members have no ownership route", (await send(HttpMethod.Get, $"/api/swoovr-places/{place.Id}/ownership", "memberA", null)).Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
            // Transfer, then revoke.
            var moved = await send(HttpMethod.Put, owner, "admin", Assign(null, otherName, orgId, "Sale contract SC-7"));
            check("ownership routes: Admin transfers to another organisation", moved.Status == HttpStatusCode.OK && moved.Body.GetProperty("owner").GetProperty("organisation").GetString() == otherName
                && moved.Body.GetProperty("claims").EnumerateArray().Any(x => x.GetProperty("status").GetString() == "revoked" && x.GetProperty("endReason").GetString() == "transferred"));
            var otherId = moved.Body.GetProperty("owner").GetProperty("organisationId").GetGuid();
            check("ownership routes: a twin organisation name is 409", (await send(HttpMethod.Put, owner, "admin", Assign(null, orgName.ToUpperInvariant(), otherId))) is { Status: HttpStatusCode.Conflict } twin
                && twin.Raw.Contains("organisation-exists"));
            var revoke = $"{owner}/revoke";
            check("ownership routes: Support can't revoke", (await send(HttpMethod.Post, revoke, "support", new SwoovrPlaceOwnerRevokeRequest(otherId))).Status == HttpStatusCode.Forbidden);
            check("ownership routes: revoking without MFA elevation is refused", (await send(HttpMethod.Post, revoke, "admin-unelevated", new SwoovrPlaceOwnerRevokeRequest(otherId))).Status == HttpStatusCode.Forbidden);
            check("ownership routes: revoking a stale owner is 409", (await send(HttpMethod.Post, revoke, "admin", new SwoovrPlaceOwnerRevokeRequest(orgId))).Status == HttpStatusCode.Conflict);
            var revoked = await send(HttpMethod.Post, revoke, "admin", new SwoovrPlaceOwnerRevokeRequest(otherId));
            check("ownership routes: Admin revokes; the place is unclaimed and listed", revoked.Status == HttpStatusCode.OK && revoked.Body.GetProperty("owner").ValueKind == JsonValueKind.Null
                && (await send(HttpMethod.Get, $"{places}/{place.Id}", "support", null)).Body.GetProperty("status").GetString() == "listed");
            check("ownership routes: deciding an unknown claim is 404, and Support can't decide claims",
                (await send(HttpMethod.Post, $"/api/admin/place-claims/{Guid.NewGuid()}/approve", "admin", new SwoovrPlaceClaimDecision("PA-1"))).Status == HttpStatusCode.NotFound
                && (await send(HttpMethod.Post, $"/api/admin/place-claims/{Guid.NewGuid()}/reject", "support", new SwoovrPlaceClaimDecision(null))).Status == HttpStatusCode.Forbidden);
            await using (var fresh = new SwoovrDbContext(options))
            {
                var entries = await fresh.AuditEntries.AsNoTracking().Where(e => e.TargetId == place.Id.ToString() && e.Action.StartsWith("swoovr-place.owner")).ToListAsync();
                check("ownership routes: assign, transfer and revoke are audited against the Admin with ids only",
                    entries.Select(e => e.Action).Order().SequenceEqual(["swoovr-place.owner-assigned", "swoovr-place.owner-revoked", "swoovr-place.owner-transferred"])
                    && entries.All(e => e.ActorAccountId == adminId && e.Detail is { } d && !d.Contains("Fictional") && !d.Contains("PA-") && !d.Contains("SC-")));
            }
            // PR 882 review: more organisations than the list returns; a search by name still finds any of them.
            var bulk = Enumerable.Range(0, 205).Select(i => new VenueOrganisation { Id = Guid.NewGuid(), Name = $"Fictional Bulk {tag} {i:000}",
                NameKey = PlaceNames.Key($"Fictional Bulk {tag} {i:000}"), CreatedAt = now, CreatedBy = adminId }).ToList();
            await using (var seed = new SwoovrDbContext(options)) { seed.VenueOrganisations.AddRange(bulk); await seed.SaveChangesAsync(); }
            check("ownership routes: the organisations list is capped", (await send(HttpMethod.Get, "/api/admin/venue-organisations", "admin", null)).Body.GetArrayLength() == PlaceOwnershipPolicy.OrganisationListLimit);
            check("ownership routes: a search by name finds an organisation past the cap", (await send(HttpMethod.Get, "/api/admin/venue-organisations?q=" + Uri.EscapeDataString($"bulk {tag} 204"), "admin", null)) is { Status: HttpStatusCode.OK } past
                && past.Body.GetArrayLength() == 1 && past.Body[0].GetProperty("id").GetGuid() == bulk[204].Id);
            check("ownership routes: an organisation found past the cap can be assigned", (await send(HttpMethod.Put, owner, "admin", Assign(bulk[204].Id, null, null))) is { Status: HttpStatusCode.OK } picked
                && picked.Body.GetProperty("owner").GetProperty("organisationId").GetGuid() == bulk[204].Id);
        }
        finally
        {
            await using var clean = new SwoovrDbContext(options);
            await clean.PlaceClaims.Where(c => c.PlaceId == place.Id).ExecuteDeleteAsync();
            await clean.SwoovrPlaces.Where(p => p.Id == place.Id).ExecuteDeleteAsync();
            await clean.VenueOrganisations.Where(o => o.Name == orgName || o.Name == otherName || o.Name.StartsWith("Fictional Bulk " + tag)).ExecuteDeleteAsync();
        }
    }

    /// <summary>
    /// D530 (issue 825): linking, the manual re-run check and its selective apply over HTTP, with a fake provider: who may call
    /// them, the outcomes recorded (and audited with the outcome word only), stale revisions and answers refused, only ticked
    /// fields taken, partner and manual values kept, one Swoovr place per Place ID, and nothing asked when Google Maps is off.
    /// </summary>
    static async Task RecheckRoutesAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check,
        Func<HttpMethod, string, string?, object?, Task<(HttpStatusCode Status, JsonElement Body, string Raw, bool NoStore)>> send, Guid adminId, Guid supportId,
        DateTimeOffset now, string run)
    {
        Task<(HttpStatusCode Status, JsonElement Body, string Raw, bool NoStore)> Send(HttpMethod method, string path, string? who, object? body = null) => send(method, path, who, body);
        const string places = "/api/admin/swoovr-places";
        var suffix = run[^8..];
        string Id(string name) => $"ChIJRoute{name}{suffix}";
        SwoovrPlace Seed(string name, string? placeId) => new()
        {
            Id = Guid.NewGuid(), Name = $"Fictional Check {name} {suffix}", NameKey = PlaceNames.Key($"Fictional Check {name} {suffix}"), Kind = SwoovrPlaceKind.Cafe,
            AddressLine1 = "3 Fictional Rd", Suburb = "Adelaide", SuburbKey = "adelaide", State = "SA", Postcode = "5000", CountryCode = "AU", Latitude = -34.95, Longitude = 138.65,
            Website = "https://check.example.test", GooglePlaceId = placeId, Status = SwoovrPlaceStatus.Listed, AddedBy = adminId, AddedAt = now, UpdatedBy = adminId, UpdatedAt = now,
            TimeZone = "Australia/Adelaide", OpeningHours = PlaceDetailsChecks.TwoKw(),
            FieldSources = new() { ["name"] = PlaceFieldSource.Manual, ["website"] = PlaceFieldSource.Partner },
        };
        ProviderPlace Provider(string placeId, string name, string? website = "https://check.example.test", string status = "OPERATIONAL", double lat = -34.95) =>
            new(placeId, name, "cafe", ["cafe"], "3 Fictional Rd, Adelaide SA 5000, Australia", [], null, lat, 138.65, null, null, website, null, status, null, null, 570);
        var changed = Seed("Changed", Id("Changed"));
        var gone = Seed("Gone", Id("Gone"));
        var quota = Seed("Quota", Id("Quota"));
        var closed = Seed("Closed", Id("Closed"));
        var loose = Seed("Loose", null);
        var all = new[] { changed, gone, quota, closed, loose };
        RoutePlaces.Answers[Id("Changed")] = new(PlaceLookupStatus.Found, Provider(Id("Changed"), $"Fictional Check Coffee {suffix}", "https://other.example.test"));
        RoutePlaces.Answers[Id("Quota")] = new(PlaceLookupStatus.Quota);
        RoutePlaces.Answers[Id("Closed")] = new(PlaceLookupStatus.Found, Provider(Id("Closed"), closed.Name, status: "CLOSED_PERMANENTLY"));
        RoutePlaces.Answers["ChIJFictionalRoute"] = new(PlaceLookupStatus.Found, Provider("ChIJFictionalRoute", RoutePlaces.Name));
        await using (var seed = new SwoovrDbContext(options))
        {
            // A rerun after a failed run starts clean: the fixed preview Place ID belongs to nobody.
            await seed.SwoovrPlaces.Where(p => p.GooglePlaceId == "ChIJFictionalRoute").ExecuteUpdateAsync(u => u.SetProperty(p => p.GooglePlaceId, (string?)null));
            seed.SwoovrPlaces.AddRange(all); await seed.SaveChangesAsync();
        }
        var added = new List<Guid>();
        async Task<SwoovrPlace> Load(Guid id) { await using var db = new SwoovrDbContext(options); return await db.SwoovrPlaces.AsNoTracking().SingleAsync(p => p.Id == id); }
        async Task<List<AuditEntry>> Audits(Guid id) { await using var db = new SwoovrDbContext(options); return await db.AuditEntries.AsNoTracking().Where(e => e.TargetId == id.ToString()).ToListAsync(); }
        try
        {
            // Who may check.
            var path = $"{places}/{changed.Id}/check";
            check("recheck: anonymous callers are refused", (await Send(HttpMethod.Post, path, null)).Status == HttpStatusCode.Unauthorized);
            check("recheck: members and Business staff are refused", (await Send(HttpMethod.Post, path, "memberA")).Status == HttpStatusCode.Forbidden
                && (await Send(HttpMethod.Post, path, "business")).Status == HttpStatusCode.Forbidden);
            check("recheck: there is no member route", (await Send(HttpMethod.Post, $"/api/swoovr-places/{changed.Id}/check", "memberA")).Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
            check("recheck: an unknown place is 404", (await Send(HttpMethod.Post, $"{places}/{Guid.NewGuid()}/check", "support")).Status == HttpStatusCode.NotFound);

            // Changed: Support runs it; a transient comparison; only the outcome and time are kept, audited with the outcome word.
            var result = await Send(HttpMethod.Post, path, "support");
            check("recheck: Support runs a check, uncached", result.Status == HttpStatusCode.OK && result.NoStore && result.Body.GetProperty("status").GetString() == "changed");
            var fields = result.Body.GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("key").GetString()!, f => f);
            check("recheck: the new name can be taken; the manual source is shown", fields["name"].GetProperty("differs").GetBoolean() && fields["name"].GetProperty("selectable").GetBoolean()
                && fields["name"].GetProperty("source").GetString() == "manual");
            check("recheck: a partner's website is kept", fields["website"].GetProperty("differs").GetBoolean() && !fields["website"].GetProperty("selectable").GetBoolean()
                && fields["website"].GetProperty("note").GetString() == "partner");
            check("recheck: hours the provider leaves out are kept", fields["hours"].GetProperty("note").GetString() == "no-value" && !fields["hours"].GetProperty("selectable").GetBoolean());
            check("recheck: the answer names its source and carries no ratings or raw payload", result.Body.GetProperty("attribution").GetString() == "Google Maps"
                && !result.Raw.Contains("rating", StringComparison.OrdinalIgnoreCase) && !result.Raw.Contains("addressComponents", StringComparison.Ordinal));
            var afterCheck = await Load(changed.Id);
            check("recheck: the outcome and time are recorded; nothing else changes", afterCheck is { LastCheckOutcome: PlaceCheckOutcome.Changed, LastCheckedAt: not null }
                && afterCheck.Name == changed.Name && afterCheck.Website == changed.Website);
            check("recheck: audited with the outcome word only", (await Audits(changed.Id)).Single(e => e.Action == "swoovr-place.checked") is { Detail: "outcome=changed" } entry
                && entry.ActorAccountId == supportId);
            var needs = await Send(HttpMethod.Get, $"{places}?view=attention&q={Uri.EscapeDataString("fictional check changed " + suffix)}", "support");
            check("recheck: Needs attention lists a changed place", needs.Body.EnumerateArray().Single().GetProperty("attention").EnumerateArray().Any(a => a.GetString() == "check-changed"));
            var view = await Send(HttpMethod.Get, $"{places}/{changed.Id}", "admin");
            check("recheck: the place shows its link, last check and sources", view.Body.GetProperty("googlePlaceId").GetString() == Id("Changed")
                && view.Body.GetProperty("lastCheckOutcome").GetString() == "changed" && view.Body.GetProperty("fieldSources").GetProperty("website").GetString() == "partner");

            // Apply: Admin only, each field by name, against the checked revision and answer.
            var revision = result.Body.GetProperty("revision").GetUInt32();
            var print = result.Body.GetProperty("fingerprint").GetString()!;
            var apply = $"{places}/{changed.Id}/check/apply";
            object Take(params string[] keys) => new SwoovrPlaceCheckApply(revision, print, keys);
            check("apply: Support can't take fields", (await Send(HttpMethod.Post, apply, "support", Take("name"))).Status == HttpStatusCode.Forbidden);
            check("apply: Admin needs MFA elevation", (await Send(HttpMethod.Post, apply, "root-unelevated", Take("name"))).Status != HttpStatusCode.OK);
            check("apply: no fields is refused", (await Send(HttpMethod.Post, apply, "admin", Take())).Status == HttpStatusCode.BadRequest
                && (await Send(HttpMethod.Post, apply, "admin", Take("rating"))).Status == HttpStatusCode.BadRequest);
            check("apply: a stale revision is refused", (await Send(HttpMethod.Post, apply, "admin", new SwoovrPlaceCheckApply(revision + 1, print, ["name"]))) is { Status: HttpStatusCode.Conflict } s1
                && s1.Raw.Contains("stale"));
            check("apply: a different answer is refused", (await Send(HttpMethod.Post, apply, "admin", new SwoovrPlaceCheckApply(revision, "not-the-same-answer", ["name"]))) is { Status: HttpStatusCode.Conflict } s2
                && s2.Raw.Contains("provider-changed"));
            check("apply: a partner's value can't be taken", (await Send(HttpMethod.Post, apply, "admin", Take("website"))).Status == HttpStatusCode.BadRequest);
            check("apply: a value the provider didn't give can't be taken", (await Send(HttpMethod.Post, apply, "admin", Take("hours"))).Status == HttpStatusCode.BadRequest);
            check("apply: refused applies change nothing", await Load(changed.Id) is var untouched && untouched.Name == changed.Name && untouched.Revision == revision);
            var applied = await Send(HttpMethod.Post, apply, "admin", Take("name"));
            check("apply: Admin takes the ticked field only", applied.Status == HttpStatusCode.OK && applied.Body.GetProperty("applied").EnumerateArray().Select(a => a.GetString()).SequenceEqual(["name"])
                && applied.Body.GetProperty("place").GetProperty("name").GetString() == $"Fictional Check Coffee {suffix}"
                && applied.Body.GetProperty("place").GetProperty("website").GetString() == "https://check.example.test");
            var taken = await Load(changed.Id);
            check("apply: the field's source is provider-prefill-approved; others keep theirs", taken.FieldSources!["name"] == PlaceFieldSource.ProviderPrefillApproved
                && taken.FieldSources["website"] == PlaceFieldSource.Partner && taken.OpeningHours is not null && taken.TimeZone == "Australia/Adelaide");
            check("apply: the outcome is worked out again (the partner's website still differs)", taken.LastCheckOutcome == PlaceCheckOutcome.Changed);
            check("apply: audited with field names and the outcome only", (await Audits(changed.Id)).Single(e => e.Action == "swoovr-place.check-applied").Detail == "fields=name;outcome=changed");
            check("apply: the same check can't be applied twice (the row moved on)", (await Send(HttpMethod.Post, apply, "admin", Take("name"))).Status == HttpStatusCode.Conflict);

            // Other outcomes; never retired or replaced.
            var notFound = await Send(HttpMethod.Post, $"{places}/{gone.Id}/check", "support");
            check("recheck: not found is recorded and the place kept", notFound.Body.GetProperty("status").GetString() == "not-found"
                && await Load(gone.Id) is { LastCheckOutcome: PlaceCheckOutcome.NotFound, Status: SwoovrPlaceStatus.Listed, GooglePlaceId: not null });
            check("recheck: quota is recorded", (await Send(HttpMethod.Post, $"{places}/{quota.Id}/check", "support")).Body.GetProperty("status").GetString() == "quota"
                && (await Load(quota.Id)).LastCheckOutcome == PlaceCheckOutcome.Quota);
            var closedCheck = await Send(HttpMethod.Post, $"{places}/{closed.Id}/check", "support");
            check("recheck: closed is recorded, never retired", closedCheck.Body.GetProperty("status").GetString() == "closed"
                && closedCheck.Body.GetProperty("warnings").EnumerateArray().Single().GetString() == "closed-permanently" && await Load(closed.Id) is { Status: SwoovrPlaceStatus.Listed, LastCheckOutcome: PlaceCheckOutcome.Closed });
            var attention = (await Send(HttpMethod.Get, $"{places}?view=attention&q={suffix}", "support")).Body.EnumerateArray()
                .ToDictionary(p => p.GetProperty("id").GetGuid(), p => p.GetProperty("attention").EnumerateArray().Select(a => a.GetString()).ToList());
            check("recheck: Needs attention lists not found and closed, not quota", attention[gone.Id].Contains("check-not-found") && attention[closed.Id].Contains("check-closed")
                && !attention.ContainsKey(quota.Id));
            var calls = RoutePlaces.DetailCalls;
            var notLinked = await Send(HttpMethod.Post, $"{places}/{loose.Id}/check", "support");
            check("recheck: an unlinked place asks nothing and records nothing", notLinked.Body.GetProperty("status").GetString() == "not-linked" && RoutePlaces.DetailCalls == calls
                && await Load(loose.Id) is { LastCheckedAt: null, LastCheckOutcome: null } && !(await Audits(loose.Id)).Any(e => e.Action == "swoovr-place.checked"));

            // Link an existing place after a duplicate review; one Swoovr place per Place ID.
            var review = await Send(HttpMethod.Post, $"{places}/{loose.Id}/link/review", "admin", new { url = "https://maps.app.goo.gl/FictionalRouteToken" });
            check("link: the review compares independently sourced details and saves nothing", review.Status == HttpStatusCode.OK && review.NoStore
                && review.Body.GetProperty("status").GetString() == "found" && review.Body.GetProperty("placeId").GetString() == "ChIJFictionalRoute"
                && !review.Body.GetProperty("sameName").GetBoolean() && review.Body.GetProperty("sameSuburb").ValueKind == JsonValueKind.Null
                && review.Body.GetProperty("linkedTo").ValueKind == JsonValueKind.Null && (await Load(loose.Id)).GooglePlaceId is null);
            check("link: Support can't review or link", (await Send(HttpMethod.Post, $"{places}/{loose.Id}/link/review", "support", new { url = "https://maps.app.goo.gl/FictionalRouteToken" })).Status == HttpStatusCode.Forbidden
                && (await Send(HttpMethod.Post, $"{places}/{loose.Id}/link", "support", new SwoovrPlaceLinkRequest("ChIJFictionalRoute", 0))).Status == HttpStatusCode.Forbidden);
            var looseRevision = review.Body.GetProperty("revision").GetUInt32();
            check("link: a Place ID another place has is refused", (await Send(HttpMethod.Post, $"{places}/{loose.Id}/link", "admin", new SwoovrPlaceLinkRequest(Id("Changed"), looseRevision))) is { Status: HttpStatusCode.Conflict } dup
                && dup.Raw.Contains("place-linked"));
            check("link: an invalid Place ID is refused", (await Send(HttpMethod.Post, $"{places}/{loose.Id}/link", "admin", new SwoovrPlaceLinkRequest("../admin", looseRevision))).Status == HttpStatusCode.BadRequest);
            check("link: a stale revision is refused", (await Send(HttpMethod.Post, $"{places}/{loose.Id}/link", "admin", new SwoovrPlaceLinkRequest("ChIJFictionalRoute", looseRevision + 1))).Status == HttpStatusCode.Conflict);
            check("link: a Place ID the provider doesn't know is refused", (await Send(HttpMethod.Post, $"{places}/{loose.Id}/link", "admin", new SwoovrPlaceLinkRequest(Id("Unknown"), looseRevision))).Status == HttpStatusCode.Conflict
                && (await Load(loose.Id)).GooglePlaceId is null);
            var linked = await Send(HttpMethod.Post, $"{places}/{loose.Id}/link", "admin", new SwoovrPlaceLinkRequest("ChIJFictionalRoute", looseRevision));
            check("link: Admin links the reviewed place; only the link changes", linked.Status == HttpStatusCode.OK && await Load(loose.Id) is { GooglePlaceId: "ChIJFictionalRoute", LastCheckOutcome: PlaceCheckOutcome.Found } l
                && l.Name == loose.Name && l.Website == loose.Website && (await Audits(loose.Id)).Any(e => e.Action == "swoovr-place.linked" && e.Detail == null));
            check("link: a preview names the place already linked", (await Send(HttpMethod.Post, $"{places}/google-preview", "admin", new { url = "https://maps.app.goo.gl/FictionalRouteToken" }))
                .Body.GetProperty("linkedTo").GetProperty("id").GetGuid() == loose.Id);

            // Add a place from a preview: its Place ID and the fields kept from the preview.
            object New(string name, string? placeId, params string[] kept) => new SwoovrPlaceRequest(name, "cafe", "5 Fictional Rd", null, "Adelaide", "SA", "5000", "AU", -34.96, 138.66, null,
                "https://new.example.test", Source: SwoovrPlaceSources.GoogleMapsPrefill, GooglePlaceId: placeId, ProviderFields: kept);
            check("add: a Place ID already linked is refused", (await Send(HttpMethod.Post, places, "admin", New($"Fictional Check New {suffix}", "ChIJFictionalRoute", "name"))) is { Status: HttpStatusCode.Conflict } taken2
                && taken2.Raw.Contains("place-linked"));
            check("add: an unknown provider field is refused", (await Send(HttpMethod.Post, places, "admin", New($"Fictional Check New {suffix}", Id("New"), "rating"))).Status == HttpStatusCode.BadRequest);
            var fresh = await Send(HttpMethod.Post, places, "admin", New($"Fictional Check New {suffix}", Id("New"), "name", "address"));
            check("add: a prefilled place keeps its Place ID", fresh.Status == HttpStatusCode.OK && fresh.Body.GetProperty("googlePlaceId").GetString() == Id("New"));
            var freshId = fresh.Body.GetProperty("id").GetGuid(); added.Add(freshId);
            var sources = (await Load(freshId)).FieldSources!;
            check("add: kept fields are provider-prefill-approved, the rest manual", sources["name"] == PlaceFieldSource.ProviderPrefillApproved && sources["address"] == PlaceFieldSource.ProviderPrefillApproved
                && sources["website"] == PlaceFieldSource.Manual && sources["kind"] == PlaceFieldSource.Manual && sources["map-point"] == PlaceFieldSource.Manual && !sources.ContainsKey("hours"));
            // PR 879 review: a prefilled save that kept the suggested phone keeps the preview's structured extension (the phone
            // field has no room for one), and the member card's phone link carries it. A phone staff typed is parsed as usual.
            object WithPhone(string name, string phone, string? extension, params string[] kept) => new SwoovrPlaceRequest(name, "cafe", "8 Fictional Rd", null, "Adelaide", "SA",
                "5000", "AU", null, null, phone, null, Source: SwoovrPlaceSources.GoogleMapsPrefill, GooglePlaceId: null, ProviderFields: kept, PhoneExtension: extension);
            var withExtension = await Send(HttpMethod.Post, places, "admin", WithPhone($"Fictional Check Extension {suffix}", "+61882125599", "42", "name", "phone"));
            var extensionId = withExtension.Body.GetProperty("id").GetGuid(); added.Add(extensionId);
            check("add: a kept prefilled phone keeps the preview's extension", withExtension.Status == HttpStatusCode.OK
                && await Load(extensionId) is { PhoneE164: "+61882125599", PhoneExtension: "42" });
            var extensionCard = await Send(HttpMethod.Get, $"/api/swoovr-places/{extensionId}", "memberA");
            check("add: the member card's phone link includes the extension", extensionCard.Status == HttpStatusCode.OK
                && Swoovr.Client.PlaceDetailsText.PhoneLink(JsonSerializer.Deserialize<SwoovrPlacePhone>(extensionCard.Body.GetProperty("phoneParts").GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web)))
                    == "tel:+61882125599;ext=42");
            var typedPhone = await Send(HttpMethod.Post, places, "admin", WithPhone($"Fictional Check Typed Phone {suffix}", "+61882125511", "42", "name"));
            var typedId = typedPhone.Body.GetProperty("id").GetGuid(); added.Add(typedId);
            check("add: a phone staff changed takes no preview extension", await Load(typedId) is { PhoneE164: "+61882125511", PhoneExtension: null });
            check("add: an extension that isn't digits is refused", (await Send(HttpMethod.Post, places, "admin", WithPhone($"Fictional Check Bad Extension {suffix}", "+61882125599", "4a", "phone"))).Status
                == HttpStatusCode.BadRequest);
            var manual = await Send(HttpMethod.Post, places, "admin", new SwoovrPlaceRequest($"Fictional Check Manual {suffix}", "cafe", "6 Fictional Rd", null, "Adelaide", null, null, "AU", null, null, null, null,
                Source: SwoovrPlaceSources.Manual, GooglePlaceId: Id("Manual"), ProviderFields: ["name"]));
            var manualId = manual.Body.GetProperty("id").GetGuid(); added.Add(manualId);
            check("add: a manual save ignores a Place ID and provider fields", await Load(manualId) is { GooglePlaceId: null } m && m.FieldSources!.Values.All(v => v == PlaceFieldSource.Manual));
            var edit = await Send(HttpMethod.Put, $"{places}/{freshId}", "admin", new SwoovrPlaceRequest($"Fictional Check New {suffix}", "cafe", "5 Fictional Rd", null, "Adelaide", "SA", "5000", "AU",
                -34.96, 138.66, null, "https://edited.example.test", Source: SwoovrPlaceSources.Manual));
            check("edit: a changed field becomes manual; unchanged ones keep their source", edit.Status == HttpStatusCode.OK && await Load(freshId) is { GooglePlaceId: not null } e
                && e.FieldSources!["website"] == PlaceFieldSource.Manual && e.FieldSources["name"] == PlaceFieldSource.ProviderPrefillApproved && e.FieldSources["address"] == PlaceFieldSource.ProviderPrefillApproved);

            // Google Maps off: nothing is asked, nothing recorded, nothing linked.
            RoutePlaces.Off = PlaceLookupStatus.Disabled;
            calls = RoutePlaces.DetailCalls;
            var off = await Send(HttpMethod.Post, $"{places}/{changed.Id}/check", "support");
            var stamp = (await Load(changed.Id)).LastCheckedAt;
            check("off: a check says Google Maps is off and asks nothing", off.Body.GetProperty("status").GetString() == "disabled" && RoutePlaces.DetailCalls == calls
                && off.Body.GetProperty("message").GetString()!.Contains("turned off") && (await Load(changed.Id)).LastCheckedAt == stamp);
            check("off: linking is refused", (await Send(HttpMethod.Post, $"{places}/{gone.Id}/link", "admin", new SwoovrPlaceLinkRequest(Id("Spare"), (await Load(gone.Id)).Revision))) is { Status: HttpStatusCode.Conflict } offLink
                && offLink.Raw.Contains("disabled") && (await Load(gone.Id)).GooglePlaceId == Id("Gone"));
            check("off: applying is refused", (await Send(HttpMethod.Post, $"{places}/{changed.Id}/check/apply", "admin", new SwoovrPlaceCheckApply((await Load(changed.Id)).Revision, print, ["name"]))) is { Status: HttpStatusCode.Conflict } offApply
                && offApply.Raw.Contains("disabled"));
            RoutePlaces.Off = null;

            // Unlink: forgets the link and the last check; the place's values stay.
            var unlinked = await Send(HttpMethod.Post, $"{places}/{loose.Id}/unlink", "admin");
            check("unlink: Admin removes the link only", unlinked.Status == HttpStatusCode.OK && await Load(loose.Id) is { GooglePlaceId: null, LastCheckOutcome: null, LastCheckedAt: null } u
                && u.Name == loose.Name && (await Audits(loose.Id)).Any(a => a.Action == "swoovr-place.unlinked"));
            check("unlink: Support can't", (await Send(HttpMethod.Post, $"{places}/{changed.Id}/unlink", "support")).Status == HttpStatusCode.Forbidden);
            check("audit: no place content in any check, link or apply entry", await new SwoovrDbContext(options).AuditEntries.Where(a => a.Action.StartsWith("swoovr-place.")
                && (a.Detail ?? "").Contains("Fictional")).CountAsync() == 0);
        }
        finally
        {
            RoutePlaces.Off = null;
            await using var clean = new SwoovrDbContext(options);
            var ids = all.Select(p => p.Id).Concat(added).ToList();
            await clean.SwoovrPlaces.Where(p => ids.Contains(p.Id)).ExecuteDeleteAsync();
        }
    }

    /// <summary>D523: a fictional ready provider for the preview route (the configured one is off without a key). D530: Place
    /// Details by id answer from <see cref="Answers"/> (not found otherwise); <see cref="Off"/> switches it off.</summary>
    sealed class RoutePlaces : IPlaceDetailsProvider
    {
        public const string Name = "Fictional Route Café";
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, PlaceLookup> Answers = new();
        public static PlaceLookupStatus? Off { get; set; }
        public static int DetailCalls;
        public PlaceLookupStatus? Unavailable => Off;
        public Task<PlaceLookup> DetailsAsync(string placeId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref DetailCalls);
            return Task.FromResult(Answers.TryGetValue(placeId, out var answer) ? answer : new PlaceLookup(PlaceLookupStatus.NotFound));
        }
        public Task<PlaceLookup> LookupAsync(Uri mapsLink, CancellationToken cancellationToken) => Task.FromResult(new PlaceLookup(PlaceLookupStatus.Found,
            new ProviderPlace("ChIJFictionalRoute", Name, "cafe", ["cafe"], "1 Fictional Rd, Adelaide SA 5000, Australia", [], null, -34.9, 138.6, null, null, null, null,
                "OPERATIONAL", null, null, 570)));
    }

    /// <summary>The API's route maps and middleware order, in-process on a loopback port; authentication reads a fixture key.</summary>
    sealed class Host : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Http { get; init; }

        public static async Task<Host> StartAsync(DbContextOptions<SwoovrDbContext> options, KeycloakOptions keycloak, IReadOnlyDictionary<string, ClaimsPrincipal> principals, FakeIdentity identity)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Staff:LocalPasswords"] = "true", ["Phone:Required"] = "false",
                // A credentialed provider address the status routes must never repeat.
                // Under the keys MediaSetup.AddSwoovrMedia reads, so the registered ScreeningOptions hold them (checked below).
                ["Media:Screening:BaseUrl"] = $"https://screener:{Secret}@screening.example.test/",
                ["Media:Screening:ApiKey"] = ApiKey,
                // No screening worker in this host: it must not process other checks' pending photos (as Cli.cs does).
                ["Media:Screening:Worker"] = "false",
            });
            using (var probe = new SwoovrDbContext(options)) builder.Configuration["ConnectionStrings:Swoovr"] = probe.Database.GetConnectionString();
            // The API's own registrations (Program.cs), without its workers; then fixture providers replace the outside services.
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton(keycloak);
            builder.Services.AddSingleton(new SessionEvidencePolicy(new SessionEvidenceOptions(keycloak.AppleAlias, keycloak.GoogleAlias, keycloak.StaffSsoAlias)));
            builder.Services.AddSwoovrPersistence(builder.Configuration.GetConnectionString("Swoovr"));
            builder.Services.AddScoped<AccountResolver>();
            builder.Services.AddScoped<Swoovr.Api.Ticketing.TicketingActorFactory>();
            builder.Services.AddSingleton<Swoovr.Api.Ticketing.TicketingStaffSignal>();
            builder.Services.AddScoped<Swoovr.Api.Ticketing.TicketingStaffSync>();
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<Founders>();
            builder.Services.AddSwoovrProviders(builder.Configuration);
            MediaSetup.AddSwoovrMedia(builder.Services, builder.Configuration, builder.Environment, true);
            Swoovr.Api.Ticketing.AttachmentScanningSetup.AddSwoovrAttachmentScanning(builder.Services, builder.Configuration, builder.Environment, true);
            builder.Services.AddSwoovrApplicationEmail(builder.Configuration, true, builder.Environment.EnvironmentName);
            builder.Services.AddSingleton<ImageProcessingHealth>();
            builder.Services.AddSingleton<IMediaScreening, ReadyScreening>();
            builder.Services.AddSingleton<IAttachmentMalwareScanner, ReadyScanner>();
            builder.Services.AddSingleton<IIdentityAdmin>(identity);
            builder.Services.AddSingleton<IPlaceDetailsProvider, RoutePlaces>();
            builder.Services.AddSingleton<MessagesConnections>();
            builder.Services.AddSingleton(principals);
            builder.Services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>(Scheme, null);
            builder.Services.AddAuthorization();
            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseMiddleware<MemberMutationAuthority>();
            app.UseMiddleware<MfaPrivilegedMiddleware>();
            RegistrationEndpoints.Map(app);
            ImageProcessingStatusEndpoints.Map(app);
            AccountInspectionEndpoints.Map(app);
            AccountControlEndpoints.Map(app);
            SignInEndpoints.Map(app);
            AdminEndpoints.Map(app);
            Swoovr.Api.Places.SwoovrPlaceEndpoints.Map(app);
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            return new Host { App = app, Http = new HttpClient { BaseAddress = new Uri(address) } };
        }

        public async ValueTask DisposeAsync() { Http.Dispose(); await App.StopAsync(); await App.DisposeAsync(); }
    }

    sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
        IReadOnlyDictionary<string, ClaimsPrincipal> principals) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(Request.Headers["X-Route-Check-User"].ToString() is { Length: > 0 } key && principals.TryGetValue(key, out var user)
                ? AuthenticateResult.Success(new AuthenticationTicket(user, Scheme.Name)) : AuthenticateResult.NoResult());
    }

    /// <summary>Holds the configured <see cref="Swoovr.Infrastructure.Media.ScreeningOptions"/> like the real screener; always ready.</summary>
    sealed class ReadyScreening(Swoovr.Infrastructure.Media.ScreeningOptions options) : IMediaScreening
    {
        public Swoovr.Infrastructure.Media.ScreeningOptions Options => options;
        public string Name => "image-moderation-api";
        public Task<ScreeningResponse> ScreenAsync(byte[] image, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool?> ReadyAsync(CancellationToken cancellationToken) => Task.FromResult<bool?>(true);
    }

    sealed class ReadyScanner : IAttachmentMalwareScanner
    {
        public string Name => "clamav";
        public Task<MalwareScanResult> ScanAsync(Stream content, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> HealthyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    /// <summary>Keycloak sessions per subject; records every session ended and by whom.</summary>
    sealed class FakeIdentity : IIdentityAdmin
    {
        public Dictionary<string, List<string>> Sessions { get; } = [];
        public List<(string Subject, string Session)> Ended { get; } = [];
        public bool Configured => true;
        public Task<IdentitySignIns?> SignInsAsync(string subject, CancellationToken ct) => Task.FromResult<IdentitySignIns?>(Sessions.TryGetValue(subject, out var ids)
            ? new IdentitySignIns(ids.Select(id => new IdentitySession(id, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow, ["swoovr-web"])).ToList(), [], true, false) : null);
        public Task<bool> EndSessionAsync(string subject, string sessionId, CancellationToken ct)
        {
            Ended.Add((subject, sessionId));
            return Task.FromResult(Sessions.TryGetValue(subject, out var ids) && ids.Remove(sessionId));
        }
        public Task<bool> SignOutEverywhereAsync(string subject, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> SignOutOtherSessionsAsync(string subject, string? keep, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> DeleteUserAsync(string subject, CancellationToken ct) => throw new NotSupportedException();
        public Task<UnlinkOutcome> UnlinkProviderAsync(string subject, string alias, CancellationToken ct) => throw new NotSupportedException();
    }
}
