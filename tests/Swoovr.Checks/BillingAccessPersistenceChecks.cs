using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Swoovr.Api.Accounts;
using Swoovr.Api.Auth;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>#797 (D567): who can change Billing permissions, how they are stored, and that they end with the role.</summary>
static class BillingAccessPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        await using var db = new SwoovrDbContext(options); await db.Database.MigrateAsync();
        var now = PgClock.UtcNow; var keycloak = new KeycloakOptions { BaseUrl = "https://auth.example.test" }; var issuer = keycloak.Issuer(keycloak.StaffRealm);
        Account Staff(bool root = false) => new() { Id = Guid.NewGuid(), Issuer = issuer, Subject = Guid.NewGuid().ToString(), Realm = AccountRealm.Staff, Status = AccountStatus.Active, IsRootAdmin = root, CreatedAt = now, LastSeenAt = now };
        Account root = Staff(true), admin = Staff(), clerk = Staff(), plain = Staff();
        db.Accounts.AddRange(root, admin, clerk, plain);
        RoleGrant Grant(Account a, AccountRole role) => new() { Id = Guid.NewGuid(), AccountId = a.Id, Role = role, GrantedAt = now };
        db.RoleGrants.AddRange(Grant(admin, AccountRole.Admin), Grant(clerk, AccountRole.Billing), Grant(plain, AccountRole.Support));
        await db.SaveChangesAsync();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Staff:LocalPasswords"] = "true" }).Build();
        ClaimsPrincipal User(Account a, int minutesAgo = 0) => new(new ClaimsIdentity([new("iss", issuer), new("sub", a.Subject), new("email_verified", "true"), new("auth_time", PgClock.UtcNow.AddMinutes(-minutesAgo).ToUnixTimeSeconds().ToString()),
            new("iat", PgClock.UtcNow.ToUnixTimeSeconds().ToString()), new("amr", "pwd"), new("amr", "otp"), new("sid", "billing-" + a.Id), new("azp", "swoovr-admin-web")], "checks"));
        async Task<T> With<T>(Func<AccountResolver, Task<T>> run)
        {
            await using var own = new SwoovrDbContext(options);
            using var services = new ServiceCollection().AddSingleton(own).AddSingleton<IConfiguration>(config).AddSingleton(TimeProvider.System).BuildServiceProvider();
            return await run(new AccountResolver(services, keycloak, new SessionEvidencePolicy(new()), TimeProvider.System, config, new DevEnvironment(), NullLogger<AccountResolver>.Instance));
        }
        var users = new[] { User(root), User(admin) };
        Task<IResult> Change(ClaimsPrincipal user, Account target, long revision, params string[] permissions) =>
            With(r => StaffAccountEndpoints.BillingPermissionsAsync(target.Id, new(permissions, revision, "billing-access", true), user, r, TimeProvider.System, CancellationToken.None));
        async Task<RoleGrant?> Stored() { await using var own = new SwoovrDbContext(options); return await own.RoleGrants.AsNoTracking().SingleOrDefaultAsync(g => g.AccountId == clerk.Id && g.Role == AccountRole.Billing); }

        check("an admin can't give Billing permissions", Status(await Change(users[1], clerk, 0, "refunds")) == 403 && (await Stored())!.BillingPermissions is null);
        check("the clerk can't give their own", Status(await Change(User(clerk), clerk, 0, "refunds")) == 403);
        check("an MFA sign-in more than an hour old isn't enough, even for the root admin", Status(await Change(User(root, 61), clerk, 0, "refunds")) == 403 && (await Stored())!.BillingPermissions is null);
        check("unknown names are refused", Status(await Change(users[0], clerk, 0, "refunds", "everything")) == 400);
        check("a person without the Billing role gets no permission", Status(await Change(users[0], plain, 0, "refunds")) == 400);
        check("the root admin gives permissions", Status(await Change(users[0], clerk, 0, "refunds", "export")) == 200);
        check("they are stored by name", await db.Database.SqlQuery<string>($"SELECT billing_permissions AS \"Value\" FROM role_grants WHERE account_id = {clerk.Id}").SingleAsync() == "Refunds, Export");
        check("an old page can't overwrite them", Status(await Change(users[0], clerk, 0, "disputes")) == 409);
        check("the change records who, why, before and after", await db.AuditEntries.AnyAsync(a => a.ActorAccountId == root.Id && a.TargetId == clerk.Id.ToString() && a.Action == "staff.billing-permissions" && a.Detail == "billing-access;>refunds,export"));
        await With(async r =>
        {
            var first = await r.ResolveAsync(User(clerk), CancellationToken.None);
            check("the permission works in a session", first!.AllowsBilling(BillingPermission.Refunds) && !first.AllowsBilling(BillingPermission.ApproveRefunds));
            check("all of them fit", Status(await Change(users[0], clerk, 1, BillingAccess.Names.Select(n => n.Name).ToArray())) == 200 && (await Stored())!.BillingPermissions == BillingAccess.Names.Aggregate(BillingPermission.None, (sum, n) => sum | n.Permission));
            check("a permission is taken away", Status(await Change(users[0], clerk, 2, "export")) == 200);
            var again = await r.ResolveAsync(User(clerk), CancellationToken.None);
            check("the same request sees it once it checks again", !again!.AllowsBilling(BillingPermission.Refunds) && again.AllowsBilling(BillingPermission.Export));
            return 0;
        });
        await db.RoleGrants.Where(g => g.AccountId == clerk.Id).ExecuteDeleteAsync();
        db.RoleGrants.Add(Grant(clerk, AccountRole.Billing)); await db.SaveChangesAsync();
        check("the role given again starts from reading only", (await Stored())!.BillingPermissions is null);
        await using var direct = new SwoovrDbContext(options);
        var refused = false;
        try { await direct.Database.ExecuteSqlAsync($"UPDATE role_grants SET billing_permissions = 'Refunds' WHERE account_id = {plain.Id}"); } catch (Npgsql.PostgresException e) { refused = e.SqlState == "23514"; }
        check("the database refuses them on another role", refused);
    }

    private static int? Status(IResult result) => result is Microsoft.AspNetCore.Http.HttpResults.ForbidHttpResult ? 403 : (result as IStatusCodeHttpResult)?.StatusCode;
    private sealed class DevEnvironment : IHostEnvironment { public string EnvironmentName { get; set; } = "Development"; public string ApplicationName { get; set; } = "Checks"; public string ContentRootPath { get; set; } = "/tmp"; public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider(); }
}
