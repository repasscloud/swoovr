using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Swoovr.Api.Accounts;
using Swoovr.Api.Notifications;
using Swoovr.Api.Profiles;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Messaging;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 835 (D542) on real PostgreSQL, fictional adults only: the private "public content updated" stamp moves only for the
/// member's own meaningful change to a visible mode (not a no-change save, a hidden mode, staff moderation or the system), each
/// version records who made it, review reminders are written once per stale update, follow the member's switch and settle
/// when they update, and the stamp and choice are in the export and go with the account.
/// </summary>
static class ProfileFreshnessPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        var owner = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.Add(new Account { Id = owner, Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active,
                Email = $"fictional-freshness-{owner:N}@example.test", CreatedAt = now.AddDays(-400), LastSeenAt = now });
            db.MemberProfiles.Add(new MemberProfile { AccountId = owner, PublicId = Guid.NewGuid(), DisplayName = "Fictional freshness", AgeStatus = AgeStatus.Attested,
                OnboardingCompletedAt = now.AddDays(-400) });
            db.MemberModes.Add(new MemberMode { AccountId = owner, ModeId = ConnectionModeIds.Friends, Enabled = true, Visible = true, About = "Fictional friends words.", UpdatedAt = now });
            db.MemberModes.Add(new MemberMode { AccountId = owner, ModeId = ConnectionModeIds.Dating, Enabled = true, Visible = false, About = "Fictional hidden words.", UpdatedAt = now });
            await db.SaveChangesAsync();
        }
        async Task<DateTimeOffset?> Stamp()
        {
            await using var db = new SwoovrDbContext(options);
            return await db.MemberProfiles.Where(p => p.AccountId == owner).Select(p => p.PublicContentUpdatedAt).SingleAsync();
        }
        async Task Capture(DateTimeOffset at, ProfileChangeOrigin origin, Action<SwoovrDbContext, MemberMode, MemberMode>? change = null)
        {
            await using var db = new SwoovrDbContext(options);
            var modes = await db.MemberModes.Where(m => m.AccountId == owner).ToDictionaryAsync(m => m.ModeId);
            change?.Invoke(db, modes[ConnectionModeIds.Friends], modes[ConnectionModeIds.Dating]);
            await db.SaveChangesAsync();
            await ProfilePrivacy.CaptureAsync(db, owner, at, origin, default);
        }

        var t1 = now.AddMinutes(-50);
        await Capture(t1, ProfileChangeOrigin.Member);
        check("D542 the first visible profile stamps the update", await Stamp() == t1);
        await Capture(t1.AddMinutes(1), ProfileChangeOrigin.Member);
        check("D542 a save that changes nothing moves nothing", await Stamp() == t1);
        await Capture(t1.AddMinutes(2), ProfileChangeOrigin.Member, (_, _, dating) => dating.About = "Fictional hidden words, edited.");
        await using (var db = new SwoovrDbContext(options))
            check("D542 a hidden mode's edit is versioned (for moderation) but stamps nothing",
                await db.ProfileVersions.AnyAsync(v => v.AccountId == owner && v.ModeId == ConnectionModeIds.Dating && v.CapturedAt == t1.AddMinutes(2)) && await Stamp() == t1);
        await Capture(t1.AddMinutes(3), ProfileChangeOrigin.Member, (_, friends, _) => friends.ShareCoreAbout = true);
        check("D542 a setting nobody sees (Share my About behind the mode's own words) stamps nothing", await Stamp() == t1);
        await Capture(t1.AddMinutes(4), ProfileChangeOrigin.Staff, (_, friends, _) => friends.About = null);
        await using (var db = new SwoovrDbContext(options))
            check("D542 staff moderation is versioned as Staff and stamps nothing",
                await db.ProfileVersions.AnyAsync(v => v.AccountId == owner && v.CapturedAt == t1.AddMinutes(4) && v.Origin == ProfileChangeOrigin.Staff) && await Stamp() == t1);
        await Capture(t1.AddMinutes(5), ProfileChangeOrigin.System, (_, friends, _) => friends.About = "Fictional system change.");
        check("D542 a system change stamps nothing", await Stamp() == t1);
        var t2 = t1.AddMinutes(6);
        await Capture(t2, ProfileChangeOrigin.Member, (_, friends, _) => friends.About = "Fictional new friends words.");
        check("D542 the member's own visible change stamps it", await Stamp() == t2);
        await using (var db = new SwoovrDbContext(options))
            check("D542 the member's version records who made it", await db.ProfileVersions.AnyAsync(v => v.AccountId == owner && v.CapturedAt == t2 && v.Origin == ProfileChangeOrigin.Member));

        // PR 912 review: with no photos in a visible mode the text picture shows there, so editing it is an update.
        var t3 = t2.AddMinutes(1);
        await using (var db = new SwoovrDbContext(options))
        {
            (await db.MemberProfiles.SingleAsync(p => p.AccountId == owner)).PictureText = "Fictional text picture";
            await db.SaveChangesAsync();
            await ProfilePrivacy.CaptureAsync(db, owner, t3, ProfileChangeOrigin.Member, default);
        }
        check("D542 a text-picture edit counts while no photos show", await Stamp() == t3);

        // PR 912 review round 3: identity changes stamp only where they show (Friends visible, Dating hidden here).
        async Task Identity(DateTimeOffset at, bool presentation, bool orientation)
        {
            await using var db = new SwoovrDbContext(options);
            await MatchingEndpoints.IdentityShownChangedAsync(db, owner, presentation, orientation, at, default);
            await db.SaveChangesAsync();
        }
        await Identity(t3.AddMinutes(1), presentation: false, orientation: true);
        check("D542 an orientation change stamps nothing while Dating is hidden (orientation shows only in Dating)", await Stamp() == t3);
        await Identity(t3.AddMinutes(2), presentation: true, orientation: false);
        check("D542 a gender, pronoun or age change shown in a visible mode stamps it", await Stamp() == t3.AddMinutes(2));
        await using (var db = new SwoovrDbContext(options))
            await db.MemberModes.Where(m => m.AccountId == owner && m.ModeId == ConnectionModeIds.Dating).ExecuteUpdateAsync(u => u.SetProperty(m => m.Visible, true));
        await Identity(t3.AddMinutes(3), presentation: false, orientation: true);
        check("D542 an orientation change stamps once Dating is visible", await Stamp() == t3.AddMinutes(3));
        await using (var db = new SwoovrDbContext(options))
            await db.MemberModes.Where(m => m.AccountId == owner).ExecuteUpdateAsync(u => u.SetProperty(m => m.Visible, false));
        await Identity(t3.AddMinutes(4), presentation: true, orientation: true);
        check("D542 with no visible mode an identity change stamps nothing", await Stamp() == t3.AddMinutes(3));
        await using (var db = new SwoovrDbContext(options))
            await db.MemberModes.Where(m => m.AccountId == owner && m.ModeId == ConnectionModeIds.Friends).ExecuteUpdateAsync(u => u.SetProperty(m => m.Visible, true));

        // PR 912 review: a suspended member is left out before the batch limit (they could never receive one).
        var barred = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.Add(new Account { Id = barred, Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active,
                Email = $"fictional-barred-{barred:N}@example.test", CreatedAt = now.AddDays(-400), LastSeenAt = now });
            db.MemberProfiles.Add(new MemberProfile { AccountId = barred, PublicId = Guid.NewGuid(), DisplayName = "Fictional suspended", AgeStatus = AgeStatus.Attested,
                OnboardingCompletedAt = now.AddDays(-400), PublicContentUpdatedAt = now.AddDays(-300) });
            db.MemberModes.Add(new MemberMode { AccountId = barred, ModeId = ConnectionModeIds.Friends, Enabled = true, Visible = true, UpdatedAt = now });
            db.Sanctions.Add(new Sanction { Id = Guid.NewGuid(), AccountId = barred, Kind = SanctionKind.Suspension, Reason = "Fictional suspension", StartsAt = now.AddDays(-1),
                CreatedBy = barred, CreatedByRole = AccountRole.Admin });
            await db.SaveChangesAsync();
        }

        // Reminders: due once the stamp is older than the reminder age, once per stale update, and settled by an update.
        var stale = now.AddDays(-200);
        await using (var db = new SwoovrDbContext(options))
            await db.MemberProfiles.Where(p => p.AccountId == owner).ExecuteUpdateAsync(u => u.SetProperty(p => p.PublicContentUpdatedAt, stale));
        var mail = new Mail();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Profiles:Freshness:ReminderDays"] = "180" }).Build();
        async Task<int> Sweep(DateTimeOffset at)
        {
            await using var db = new SwoovrDbContext(options);
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton<IConfiguration>(configuration).BuildServiceProvider();
            return await new Notifier(services, new NoPush(), mail, NullLogger<Notifier>.Instance).ProfileRemindersAsync(at, default);
        }
        async Task<List<Notification>> Reminders()
        {
            await using var db = new SwoovrDbContext(options);
            return await db.Notifications.AsNoTracking().Where(n => n.AccountId == owner && n.Kind == NotificationKind.ProfileReminder).ToListAsync();
        }
        await Sweep(now);
        var written = await Reminders();
        check("D542 a stale profile gets one private reminder, keyed to the update it is about",
            written.Count == 1 && written[0] is { ActorAccountId: null, ModeId: null, SubjectId: null } && written[0].DedupeKey == ProfileFreshness.Dedupe(stale));
        await Sweep(now.AddMinutes(15));
        check("D542 the sweep is idempotent", (await Reminders()).Count == 1);
        await using (var db = new SwoovrDbContext(options))
            check("PR 912 review: a suspended member gets no reminder", !await db.Notifications.AnyAsync(n => n.AccountId == barred && n.Kind == NotificationKind.ProfileReminder));
        await using (var db = new SwoovrDbContext(options))
        {
            var deliveries = await db.NotificationDeliveries.Where(d => d.NotificationId == written[0].Id).ToListAsync();
            check("D542 push and email follow the member's switches (email on, no push device)",
                deliveries.Any(d => d.Channel == "email" && d.Status == "sent") && deliveries.Any(d => d.Channel == "push" && d.Status == "no-device") && mail.Sent == 1);
            check("D542 the email names no person, mode or detail", mail.Body.Contains("a reminder to review your profile") && !mail.Body.Contains("Fictional"));
            var centre = await NotificationEndpoints.CentreAsync(db, owner, false, now, default);
            check("D542 the centre shows the reminder, linking to the member's own profile",
                centre.Items.Any(i => i.Kind == "profileReminder" && i.Title == ProfileFreshness.ReminderLine && i.Link == "/me/profile"));
        }
        // PR 912 review round 4: a reminder push waiting on a provider retry is suppressed by the update, never sent stale.
        async Task<NotificationDelivery> Retry(DateTimeOffset at)
        {
            await using var db = new SwoovrDbContext(options);
            var row = new NotificationDelivery { NotificationId = written[0].Id, Channel = "push", DeviceId = Guid.NewGuid(), Status = "retry", Attempts = 1, At = at, NextAttemptAt = at };
            db.NotificationDeliveries.Add(row);
            await db.SaveChangesAsync();
            return row;
        }
        async Task<string> StatusOf(NotificationDelivery row)
        {
            await using var db = new SwoovrDbContext(options);
            return await db.NotificationDeliveries.Where(d => d.Id == row.Id).Select(d => d.Status).SingleAsync();
        }
        var waiting = await Retry(now);
        await Capture(now.AddMinutes(1), ProfileChangeOrigin.Member, (_, friends, _) => friends.About = "Fictional refreshed words.");
        check("D542 the update suppresses a reminder push awaiting retry", await StatusOf(waiting) == "suppressed");
        var raced = await Retry(now.AddMinutes(2));
        await using (var db = new SwoovrDbContext(options))
        {
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton<IConfiguration>(configuration).BuildServiceProvider();
            await new Notifier(services, new NoPush(), mail, NullLogger<Notifier>.Instance).DispatchClosureAsync(written[0].Id, now.AddMinutes(3), default, retry: true);
        }
        check("D542 a due retry of a handled reminder is suppressed at dispatch, with no new email", await StatusOf(raced) == "suppressed" && mail.Sent == 1);
        await using (var db = new SwoovrDbContext(options))
        {
            check("D542 updating settles the unread reminder", (await Reminders()).All(n => n.ReadAt is not null));
            var centre = await NotificationEndpoints.CentreAsync(db, owner, false, now.AddMinutes(2), default);
            check("D542 a handled reminder leaves the centre", !centre.Items.Any(i => i.Kind == "profileReminder"));
        }
        await Sweep(now.AddMinutes(30));
        check("D542 no new reminder after an update", (await Reminders()).Count == 1);

        // PR 912 review round 6: each reminder is revalidated from the database at the member's turn, under their profile row
        // lock, never from the batch's detached copy.
        var racer = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.Add(new Account { Id = racer, Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active,
                Email = $"fictional-racer-{racer:N}@example.test", CreatedAt = now.AddDays(-400), LastSeenAt = now });
            db.MemberProfiles.Add(new MemberProfile { AccountId = racer, PublicId = Guid.NewGuid(), DisplayName = "Fictional racer", AgeStatus = AgeStatus.Attested,
                OnboardingCompletedAt = now.AddDays(-400), PublicContentUpdatedAt = now.AddDays(-250) });
            db.MemberModes.Add(new MemberMode { AccountId = racer, ModeId = ConnectionModeIds.Friends, Enabled = true, Visible = true, UpdatedAt = now });
            await db.SaveChangesAsync();
        }
        async Task<bool> Remind(DateTimeOffset at)
        {
            await using var db = new SwoovrDbContext(options);
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton<IConfiguration>(configuration).BuildServiceProvider();
            return await new Notifier(services, new NoPush(), mail, NullLogger<Notifier>.Instance).RemindAsync(racer, at, 180, default);
        }
        async Task<int> RacerReminders()
        {
            await using var db = new SwoovrDbContext(options);
            return await db.Notifications.CountAsync(n => n.AccountId == racer && n.Kind == NotificationKind.ProfileReminder);
        }
        // A stamp after the batch was read but before the member's turn: no reminder.
        await using (var db = new SwoovrDbContext(options))
        {
            await ProfilePrivacy.StampAsync(db, await db.MemberProfiles.SingleAsync(p => p.AccountId == racer), now.AddMinutes(40), default);
            await db.SaveChangesAsync();
        }
        check("D542 a member who updated after the batch was read gets no reminder at their turn", !await Remind(now.AddMinutes(41)) && await RacerReminders() == 0);
        // A stamp in flight holds the profile row: the reminder waits for it, then sees the update and writes nothing.
        await using (var db = new SwoovrDbContext(options))
            await db.MemberProfiles.Where(p => p.AccountId == racer).ExecuteUpdateAsync(u => u.SetProperty(p => p.PublicContentUpdatedAt, now.AddDays(-250)));
        var sentBefore = mail.Sent;
        await using (var stamping = new SwoovrDbContext(options))
        {
            await using var transaction = await stamping.Database.BeginTransactionAsync();
            await ProfilePrivacy.StampAsync(stamping, await stamping.MemberProfiles.SingleAsync(p => p.AccountId == racer), now.AddMinutes(42), default);
            await stamping.SaveChangesAsync();
            var pendingRemind = Remind(now.AddMinutes(43));
            await Task.Delay(500);
            var blocked = !pendingRemind.IsCompleted;
            await transaction.CommitAsync();
            check("D542 a reminder waits for an in-flight update, then writes and sends nothing", blocked && !await pendingRemind && await RacerReminders() == 0 && mail.Sent == sentBefore);
        }
        // Still stale at its turn: written and delivered once.
        await using (var db = new SwoovrDbContext(options))
            await db.MemberProfiles.Where(p => p.AccountId == racer).ExecuteUpdateAsync(u => u.SetProperty(p => p.PublicContentUpdatedAt, now.AddDays(-250)));
        check("D542 a member still stale at their turn gets one reminder", await Remind(now.AddMinutes(44)) && !await Remind(now.AddMinutes(45)) && await RacerReminders() == 1 && mail.Sent == sentBefore + 1);

        // The switch: off, nothing is written even for a stale profile.
        await using (var db = new SwoovrDbContext(options))
        {
            await db.MemberProfiles.Where(p => p.AccountId == owner).ExecuteUpdateAsync(u => u.SetProperty(p => p.PublicContentUpdatedAt, now.AddDays(-300)));
            db.NotificationSettings.Add(new NotificationSettings { AccountId = owner, ProfileReminders = false, UpdatedAt = now });
            await db.SaveChangesAsync();
        }
        await using (var db = new SwoovrDbContext(options))
            check("D542 the switch is stored off (false is saved, not the default)", !await db.NotificationSettings.Where(s => s.AccountId == owner).Select(s => s.ProfileReminders).SingleAsync());
        await Sweep(now.AddHours(1));
        check("D542 Profile review reminders off: no reminder at all", (await Reminders()).Count == 1);

        await using (var db = new SwoovrDbContext(options))
        {
            var export = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == owner), now, default));
            check("D542 the export holds the stamp and the reminder choice", export.Contains("\"PublicContentUpdatedAt\":\"") && export.Contains("\"profileReviewReminders\":false"));
            db.Accounts.Remove(await db.Accounts.SingleAsync(a => a.Id == owner));
            await db.SaveChangesAsync();
            check("D542 the stamp and the choice go with the account",
                !await db.MemberProfiles.AnyAsync(p => p.AccountId == owner) && !await db.NotificationSettings.AnyAsync(s => s.AccountId == owner));
            await db.ProfileVersions.Where(v => v.AccountId == owner).ExecuteDeleteAsync();
            await db.Notifications.Where(n => n.AccountId == owner).ExecuteDeleteAsync();
            await db.Sanctions.Where(s => s.AccountId == barred).ExecuteDeleteAsync();
            await db.Notifications.Where(n => n.AccountId == racer).ExecuteDeleteAsync();
            db.Accounts.Remove(await db.Accounts.SingleAsync(a => a.Id == racer));
            db.Accounts.Remove(await db.Accounts.SingleAsync(a => a.Id == barred));
            await db.SaveChangesAsync();
        }
    }

    private sealed class Mail : IEmailSender
    {
        public int Sent; public string Body = "";
        public Task<bool> SendAsync(EmailMessage message, CancellationToken token) { Sent++; Body = message.Text; return Task.FromResult(true); }
    }

    private sealed class NoPush : IPushSender
    {
        public string Kind => "simulated";
        public Task<PushOutcome> SendAsync(PushMessage message, CancellationToken token) => Task.FromResult(new PushOutcome("simulated"));
    }
}
