using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Swoovr.Api.Moderation;
using Swoovr.Api.Notifications;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Messaging;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D562 (issue 944) on real PostgreSQL, fictional adults only, in a database of its own (the sweep is global): the 7-day and
/// 1-day notices before free founding Plus ends, once each; founders already past three months get the 7-day notice first and
/// keep Plus until it runs out; a grant that outlasts the end needs no notice; the plan, limits, centre and staff view agree.
/// </summary>
static class FoundingPlusPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_founding_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(original) { Database = name, Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(connection).Options;
            await using (var migrate = new SwoovrDbContext(options)) await migrate.Database.MigrateAsync();
            await RunAsync(options, check);
        }
        finally { await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync(); }
    }

    private static async Task RunAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var start = new DateTimeOffset(2026, 9, 1, 9, 0, 0, TimeSpan.Zero);
        var end = start.AddMonths(3);
        var rollout = end.AddDays(26);
        Guid current = Guid.NewGuid(), past = Guid.NewGuid(), covered = Guid.NewGuid(), quiet = Guid.NewGuid(), closing = Guid.NewGuid(), removed = Guid.NewGuid(), barred = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            var place = 0;
            for (var n = 1; n <= 7; n++) db.FounderPlaces.Add(new FounderPlace { Place = n, GrantedAt = start });
            void Member(Guid id, string label, DateTimeOffset from, DateTimeOffset? endsAt, bool founder = true, AccountStatus status = AccountStatus.Active)
            {
                db.Accounts.Add(new Account { Id = id, Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = Guid.NewGuid().ToString(), Status = status,
                    Email = $"fictional-founder-{id:N}@example.test", CreatedAt = start, LastSeenAt = start });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional " + label, AgeStatus = AgeStatus.Attested,
                    FoundingMember = founder, FounderPlace = ++place, FoundingSince = from, FounderEntitlementFrom = from, FoundingPlusEndsAt = endsAt });
            }
            Member(current, "current", rollout, rollout.AddMonths(3)); Member(past, "past", start, null); Member(covered, "covered", start, null);
            Member(quiet, "quiet", start, null); Member(closing, "closing", start, null, status: AccountStatus.PendingDeletion);
            Member(removed, "removed", start, null, founder: false); Member(barred, "suspended", start, null);
            db.Entitlements.Add(new Entitlement { Id = Guid.NewGuid(), AccountId = covered, Tier = PlanTier.Plus, Source = EntitlementSource.AdminGrant, StartsAt = start,
                EndsAt = rollout.AddDays(60), Reason = "Fictional grant", CreatedAt = start });
            db.NotificationSettings.Add(new NotificationSettings { AccountId = quiet, QuietFrom = new TimeOnly(8, 0), QuietUntil = new TimeOnly(10, 0), TimeZone = "UTC", UpdatedAt = start });
            db.Sanctions.Add(new Sanction { Id = Guid.NewGuid(), AccountId = barred, Kind = SanctionKind.Suspension, Reason = "Fictional suspension", StartsAt = start, CreatedBy = barred, CreatedByRole = AccountRole.Admin });
            await db.SaveChangesAsync();
        }
        var mail = new Mail();
        async Task<int> Sweep(DateTimeOffset at)
        {
            await using var db = new SwoovrDbContext(options);
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton<IConfiguration>(new ConfigurationBuilder().Build()).BuildServiceProvider();
            return await new Notifier(services, new NoPush(), mail, NullLogger<Notifier>.Instance).FoundingPlusNoticesAsync(at, default);
        }
        async Task<string[]> Keys(Guid who)
        {
            await using var db = new SwoovrDbContext(options);
            return await db.Notifications.Where(n => n.AccountId == who && n.Kind == NotificationKind.FoundingPlusEnding).OrderBy(n => n.CreatedAt).Select(n => n.DedupeKey!).ToArrayAsync();
        }
        async Task<Swoovr.Contracts.PlanView> Plan(Guid who, DateTimeOffset at)
        {
            await using var db = new SwoovrDbContext(options);
            return await Entitlements.PlanAsync(db, await db.MemberProfiles.SingleAsync(p => p.AccountId == who), at, default);
        }
        async Task<DateTimeOffset?> Ends(Guid who) { await using var db = new SwoovrDbContext(options); return await db.MemberProfiles.Where(p => p.AccountId == who).Select(p => p.FoundingPlusEndsAt).SingleAsync(); }

        check("D562 a founder past three months keeps Plus before any notice, with no end date shown", await Plan(past, rollout) is { Tier: "plus", Source: "founding", EndsAt: null });
        check("D562 rollout: the two founders past three months who can be told now are told", await Sweep(rollout) == 2);
        var ends = rollout.AddDays(7);
        check("D562 the 7-day notice sets the end seven days ahead", (await Keys(past)).SequenceEqual([FoundingPlus.Dedupe(7)]) && await Ends(past) == ends);
        check("D562 the plan shows the real end", await Plan(past, rollout) is { Tier: "plus", Source: "founding", Complimentary: true } plan && plan.EndsAt == ends);
        check("D562 a suspended founder is told too", (await Keys(barred)).Length == 1);
        await using (var db = new SwoovrDbContext(options))
        {
            check("D563 a suspended founder can read the notice", (await NotificationEndpoints.CentreAsync(db, barred, true, rollout.AddHours(1), default)).Items.Any(i => i.Kind == "foundingPlusEnding" && i.Title.Contains("ends on")));
            var number = await db.MemberProfiles.Where(p => p.AccountId == past).Select(p => p.FounderPlace).SingleAsync();
            check("D563 the place keeps the announced end, for a restore after deletion", await db.FounderPlaces.Where(p => p.Place == number).Select(p => p.PlusEndsAt).SingleAsync() == ends);
        }
        check("D562 quiet hours wait, and Plus waits with them", (await Keys(quiet)).Length == 0 && await Ends(quiet) is null);
        check("D562 a grant that outlasts the end needs no notice", (await Keys(covered)).Length == 0 && await Ends(covered) is null);
        check("D562 no notice to a closing account or a removed founder", (await Keys(closing)).Length == 0 && (await Keys(removed)).Length == 0);
        check("D562 a founder with months left hears nothing", (await Keys(current)).Length == 0);
        check("D562 the notice is emailed without a name", mail.Sent == 2 && mail.Body.Contains("your free Swoovr Plus") && !mail.Body.Contains("Fictional"));
        check("D562 idempotent: the next sweep writes nothing and moves nothing", await Sweep(rollout.AddMinutes(15)) == 0 && await Ends(past) == ends);
        await Sweep(rollout.AddHours(3));
        check("D562 after quiet hours the notice goes, seven days ahead from then", (await Keys(quiet)).Length == 1 && await Ends(quiet) == rollout.AddHours(3).AddDays(7));
        await using (var db = new SwoovrDbContext(options))
        {
            var centre = await NotificationEndpoints.CentreAsync(db, past, false, rollout.AddHours(1), default);
            check("D562 the centre gives the date and opens Membership & billing", centre.Items.Any(i => i.Kind == "foundingPlusEnding" && i.Title == FoundingPlus.Title(ends, rollout) && i.Link == "/account/membership"));
            check("D562 staff see the end", (await ModerationEndpoints.SummaryAsync(db, past, rollout, default)).FoundingPlusEndsAt == ends);
        }
        await Sweep(ends.AddDays(-1)); await Sweep(ends.AddDays(-1).AddMinutes(15));
        check("D562 the 1-day notice, once", (await Keys(past)).SequenceEqual([FoundingPlus.Dedupe(7), FoundingPlus.Dedupe(1)]));
        check("D562 Plus to the last moment, then Free", (await Plan(past, ends.AddSeconds(-1))).Tier == "plus" && await Plan(past, ends) is { Tier: "free", Source: null, EndsAt: null });
        await using (var db = new SwoovrDbContext(options))
        {
            check("D562 the photo limit follows the plan", (await Swoovr.Api.Media.MediaEndpoints.LimitsAsync(db, [past], ends, default))[past] == MediaPolicy.ModeLimit(PlanTier.Free));
            var profile = await db.MemberProfiles.SingleAsync(p => p.AccountId == past);
            check("D562 the founding badge stays", profile.FoundingMember && BadgePolicy.For(profile, ends).Any(b => b.Badge == Badge.Founder));
        }
        await Sweep(ends.AddDays(1)); await Sweep(ends.AddDays(30));
        check("D562 nothing after the end", (await Keys(past)).Length == 2);
        // The covered founder's grant now ends inside the notice period, so the notice goes and Plus runs seven more days.
        check("D562 a covered founder is told once the grant no longer outlasts the end", (await Keys(covered)).Length == 0 && await Sweep(rollout.AddDays(55)) >= 1 && (await Keys(covered)).Length == 1);
        check("D562 the plan shows whichever Plus lasts longer", await Plan(covered, rollout.AddDays(56)) is { Source: "founding" } longer && longer.EndsAt == rollout.AddDays(62));
        var later = rollout.AddMonths(3);
        await Sweep(later.AddDays(-7)); await Sweep(later.AddDays(-1));
        check("D562 a new founder gets both notices before three months", (await Keys(current)).SequenceEqual([FoundingPlus.Dedupe(7), FoundingPlus.Dedupe(1)]) && await Ends(current) == later);
    }

    private sealed class Mail : IEmailSender
    {
        public string Body { get; private set; } = "";
        public int Sent { get; private set; }
        public Task<bool> SendAsync(EmailMessage message, CancellationToken cancellationToken) { (Body, Sent) = (message.Text, Sent + 1); return Task.FromResult(true); }
    }

    private sealed class NoPush : IPushSender
    {
        public string Kind => "simulated";
        public Task<PushOutcome> SendAsync(PushMessage message, CancellationToken token) => Task.FromResult(new PushOutcome("simulated"));
    }
}
