using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Swoovr.Api.Accounts;
using Swoovr.Api.Auth;
using Swoovr.Api.Evidence;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// #87 (D496): against real PostgreSQL (PersistenceChecks' disposable database), the actual AccountResolver adopting a
/// newly verified sign-in email signs out the member's other sessions, keeping the session (`sid`) that brought it, just
/// like a mobile change. Fictional adults; the identity provider and mail are fakes.
/// </summary>
static class EmailChangeSessionPersistenceChecks
{
    private const string Issuer = "https://issuer.example.test/realms/members";

    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Beta:Enabled"] = "false",
            ["Bans:HmacKeys:1"] = Convert.ToBase64String(Enumerable.Repeat((byte)35, 32).ToArray()),
            ["ContactHistory:Keys:1"] = Convert.ToBase64String(Enumerable.Repeat((byte)33, 32).ToArray()),
            ["ContactHistory:LookupKey"] = Convert.ToBase64String(Enumerable.Repeat((byte)34, 32).ToArray()),
        }).Build();
        using var root = new ServiceCollection().BuildServiceProvider();
        var founders = new Founders(root, config, new Mail(), NullLogger<Founders>.Instance);
        var keys = new ContactHistoryKeys(config, founders);
        var bans = new BannedIdentifierKeys(config, new Development(), founders);
        var start = DateTimeOffset.UtcNow;

        async Task<(Guid Id, string Subject)> Member(string email)
        {
            await using var db = new SwoovrDbContext(options);
            var id = Guid.NewGuid();
            var subject = Guid.NewGuid().ToString();
            db.Accounts.Add(new Account
            {
                Id = id, Issuer = Issuer, Subject = subject, Realm = AccountRealm.Members, Status = AccountStatus.Active, Email = email,
                EmailAcceptedAt = start.AddDays(-2), RegisteredFirstName = "Fictional", RegisteredLastName = "Member", RegisteredNamesConfirmedAt = start.AddDays(-2),
                CreatedAt = start.AddDays(-2), LastSeenAt = start.AddDays(-2),
            });
            db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional Email Changer", AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1991, 3, 3) });
            await db.SaveChangesAsync();
            return (id, subject);
        }

        async Task<CurrentAccount?> Resolve(string subject, string email, string? sid, Identity identity, Mail mail, DateTimeOffset at)
        {
            await using var db = new SwoovrDbContext(options);
            var registry = new BannedIdentifierRegistry(db, bans, new EvidencePreservation(root, new EvidenceKeys(config, founders), keys));
            using var services = new ServiceCollection().AddSingleton(db).AddSingleton<IHostEnvironment>(new Development()).AddSingleton<IConfiguration>(config)
                .AddSingleton(keys).AddSingleton(registry).AddSingleton<IEmailSender>(mail).AddSingleton<IIdentityAdmin>(identity).AddLogging().BuildServiceProvider();
            var claims = new List<Claim>
            {
                new("iss", Issuer), new("sub", subject), new("email", email), new("email_verified", "true"), new("amr", "pwd"),
                new("auth_time", at.ToUnixTimeSeconds().ToString()), new("iat", at.ToUnixTimeSeconds().ToString()),
            };
            if (sid is not null) claims.Add(new("sid", sid));
            var keycloak = new KeycloakOptions { BaseUrl = "https://issuer.example.test", MembersRealm = "members" };
            return await new AccountResolver(services, keycloak, new SessionEvidencePolicy(new()), new Clock(at), config, new Development(), NullLogger<AccountResolver>.Instance)
                .ResolveAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, "fictional-validated-facts")), CancellationToken.None);
        }

        async Task<List<AuditEntry>> Secured(Guid id)
        {
            await using var db = new SwoovrDbContext(options);
            return await db.AuditEntries.AsNoTracking().Where(a => a.TargetId == id.ToString() && a.Action == "email.change-secured").ToListAsync();
        }

        // A confirmed change, from the session that made it: every other session ends, this one stays.
        var (first, firstSubject) = await Member("fictional.before@example.test");
        var identity = new Identity();
        var mail = new Mail();
        var changed = await Resolve(firstSubject, "fictional.after@example.test", "fictional-current-session", identity, mail, start);
        check("D496 changed email is adopted", changed is { Account.Email: "fictional.after@example.test" });
        check("D496 other sessions are signed out, the current one kept", identity.Calls.Count == 1 && identity.Calls[0] == (firstSubject, "fictional-current-session"));
        check("D496 the change is audited as secured", (await Secured(first)) is [{ Detail: "sessions-ended" }]);
        check("D496 the old address is still told (D187)", mail.To.Contains("fictional.before@example.test") && !mail.To.Contains("fictional.after@example.test"));

        // The same address again (no change): nothing more is signed out.
        await Resolve(firstSubject, "fictional.after@example.test", "fictional-current-session", identity, mail, start.AddMinutes(10));
        check("D496 no sign-out without a change", identity.Calls.Count == 1 && (await Secured(first)).Count == 1);

        // No `sid` on the token: the current session can't be told apart, so every session ends (DEFAULT).
        var (second, secondSubject) = await Member("fictional.nosid.before@example.test");
        var noSid = new Identity();
        await Resolve(secondSubject, "fictional.nosid.after@example.test", null, noSid, new Mail(), start);
        check("D496 without a sid every session ends", noSid.Calls is [(var who, null)] && who == secondSubject);

        // The provider can't be reached: the change still applies (it is Keycloak's), the failure is audited.
        var (third, thirdSubject) = await Member("fictional.outage.before@example.test");
        var down = new Identity { Answer = false };
        var outage = await Resolve(thirdSubject, "fictional.outage.after@example.test", "fictional-outage-session", down, new Mail(), start);
        check("D496 an identity outage doesn't block the member", outage is { Account.Email: "fictional.outage.after@example.test" } && down.Calls.Count == 1);
        check("D496 an unfinished sign-out is audited", (await Secured(third)) is [{ Detail: "sessions-not-ended" }]);
        _ = second;
    }

    private sealed class Identity : IIdentityAdmin
    {
        public bool Answer = true;
        public List<(string Subject, string? Keep)> Calls { get; } = [];
        public bool Configured => true;
        public Task<bool> SignOutOtherSessionsAsync(string subject, string? keep, CancellationToken token) { Calls.Add((subject, keep)); return Task.FromResult(Answer); }
        public Task<bool> SignOutEverywhereAsync(string subject, CancellationToken token) => throw new Exception("Unexpected sign-out everywhere.");
        public Task<bool> DeleteUserAsync(string subject, CancellationToken token) => throw new Exception("Unexpected delete.");
        public Task<IdentitySignIns?> SignInsAsync(string subject, CancellationToken token) => throw new Exception("Unexpected sign-ins read.");
        public Task<bool> EndSessionAsync(string subject, string sessionId, CancellationToken token) => throw new Exception("Unexpected end session.");
        public Task<UnlinkOutcome> UnlinkProviderAsync(string subject, string alias, CancellationToken token) => throw new Exception("Unexpected unlink.");
    }

    private sealed class Mail : IEmailSender
    {
        public List<string> To { get; } = [];
        public Task<bool> SendAsync(EmailMessage message, CancellationToken token) { To.Add(message.To); return Task.FromResult(true); }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }

    private sealed class Development : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Swoovr.Checks";
        public string ContentRootPath { get; set; } = "/";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
