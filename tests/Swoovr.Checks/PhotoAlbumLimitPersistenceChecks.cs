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
using Swoovr.Api.Media;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>D569: the plan sets how many private albums a member can make, on real PostgreSQL through the member route. A downgrade keeps every album.</summary>
static class PhotoAlbumLimitPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = PgClock.UtcNow; var keycloak = new KeycloakOptions { BaseUrl = "https://auth.example.test" };
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Phone:Required"] = "false", ["Media:LinkKey"] = Convert.ToBase64String(new byte[32]) }).Build();
        var member = new Account { Id = Guid.NewGuid(), Realm = AccountRealm.Members, Issuer = keycloak.Issuer(keycloak.MembersRealm), Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now, Email = "fictional.albums." + Guid.NewGuid().ToString("N")[..8] + "@example.test", EmailAcceptedAt = now,
            RegisteredFirstName = "Fictional", RegisteredLastName = "Albums", RegisteredNamesConfirmedAt = now };
        var user = new ClaimsPrincipal(new ClaimsIdentity([new("iss", member.Issuer), new("sub", member.Subject), new("email", member.Email), new("email_verified", "true"), new("auth_time", now.ToUnixTimeSeconds().ToString()),
            new("iat", now.ToUnixTimeSeconds().ToString()), new("amr", "pwd"), new("azp", "swoovr-web"), new("sid", "albums")], "checks"));
        async Task Db(Func<SwoovrDbContext, Task> act) { await using var db = new SwoovrDbContext(options); await act(db); }
        async Task<IResult> Call(Func<AccountResolver, SwoovrDbContext, Task<IResult>> run)
        {
            await using var db = new SwoovrDbContext(options);
            using var services = new ServiceCollection().AddSingleton(db).AddSingleton<IConfiguration>(config).AddSingleton(TimeProvider.System)
                .AddSingleton(p => new MediaLinks(config, new Founders(p, config, null!, NullLogger<Founders>.Instance))).BuildServiceProvider();
            return await run(new AccountResolver(services, keycloak, new SessionEvidencePolicy(new()), TimeProvider.System, config, new DevEnvironment(), NullLogger<AccountResolver>.Instance), db);
        }
        Task<IResult> Create(string name) => Call((accounts, _) => PhotoAlbumEndpoints.CreateAsync(new(name, []), user, accounts, TimeProvider.System, CancellationToken.None));
        async Task<MyPhotosView> Mine() { MyPhotosView? view = null; await Call(async (accounts, db) => { view = await MediaEndpoints.OwnAsync(db, accounts.Services.GetRequiredService<MediaLinks>(), member.Id, PgClock.UtcNow, CancellationToken.None); return Results.Ok(); }); return view!; }
        async Task<int> Made(int tries) { var made = 0; for (var i = 0; i < tries; i++) if (Status(await Create("Fictional album " + i)) == 200) made++; return made; }
        Task Plan(PlanTier? tier) => Db(async db =>
        {
            await db.Entitlements.Where(e => e.AccountId == member.Id).ExecuteDeleteAsync();
            if (tier is { } t) { db.Entitlements.Add(new Entitlement { Id = Guid.NewGuid(), AccountId = member.Id, Tier = t, Source = EntitlementSource.AdminGrant, StartsAt = now.AddDays(-1), EndsAt = now.AddDays(30), Reason = "Fictional grant", CreatedAt = now }); await db.SaveChangesAsync(); }
        });
        await Db(async db =>
        {
            await db.Database.MigrateAsync();
            db.Accounts.Add(member);
            db.MemberProfiles.Add(new MemberProfile { AccountId = member.Id, PublicId = Guid.NewGuid(), DisplayName = "Fictional albums", AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1) });
            db.BetaEnrolments.Add(new BetaEnrolment { Id = Guid.NewGuid(), Email = member.Email!, AccountId = member.Id, CreatedAt = now, ActivatedAt = now });
            await db.SaveChangesAsync();
        });
        try
        {
            check("D569 Free makes four albums and no more", await Made(5) == 4 && Status(await Create("One more")) == 409 && (await Mine()).MaxAlbums == 4);
            await Plan(PlanTier.Plus);
            check("D569 Plus has the same four", Status(await Create("One more")) == 409 && (await Mine()).MaxAlbums == 4);
            await Plan(PlanTier.Premium);
            check("D569 Premium is offered eight", (await Mine()).MaxAlbums == 8);
            var together = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Create("Fictional extra " + i)));
            check("D569 six at once make only the four that are left", together.Count(r => Status(r) == 200) == 4 && (await Mine()).Albums!.Count == 8);
            await Plan(null);
            var after = await Mine();
            check("D569 a downgrade keeps all eight and shares none of them", after.MaxAlbums == 4 && after.Albums!.Count == 8 && after.Albums.All(a => a.Shares is null or { Count: 0 }));
            check("D569 but no new one", Status(await Create("One more")) == 409);
            async Task Delete(int count) => await Db(async db => { var ids = await db.PhotoAlbums.Where(a => a.AccountId == member.Id).Select(a => a.Id).Take(count).ToListAsync(); await db.PhotoAlbums.Where(a => ids.Contains(a.Id)).ExecuteDeleteAsync(); });
            await Delete(4);
            check("D569 nor at exactly four", Status(await Create("One more")) == 409);
            await Delete(1);
            check("D569 below four there is room again", Status(await Create("One more")) == 200 && Status(await Create("Another")) == 409);
        }
        finally { await Db(db => db.Accounts.Where(a => a.Id == member.Id).ExecuteDeleteAsync()); }
    }

    private static int? Status(IResult result) => (result as IStatusCodeHttpResult)?.StatusCode;
    private sealed class DevEnvironment : IHostEnvironment { public string EnvironmentName { get; set; } = "Development"; public string ApplicationName { get; set; } = "Checks"; public string ContentRootPath { get; set; } = "/tmp"; public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider(); }
}
