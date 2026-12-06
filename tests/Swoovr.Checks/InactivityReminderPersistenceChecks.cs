using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Swoovr.Api.Accounts;
using Swoovr.Api.Notifications;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Messaging;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 831 (D545) on real PostgreSQL, fictional adults only, in a database of its own (the sweep is global): reminders at
/// 30, 60, 90 and 180 whole UTC days away, once each, idempotent, nothing at 365; renewed activity starts over and drops a
/// waiting push retry; the switch (on by default) and the host switch; quiet hours wait; 14 days between this and a profile
/// review reminder either way; never to a bot, a suspended member or anyone not shown in any mode (hidden or paused); the
/// member's modes, visibility and account are never changed; the centre and email name no one; export and deletion.
/// </summary>
static class InactivityReminderPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_inactivity_" + Guid.NewGuid().ToString("N");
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
        // Last seen at 08:00 UTC on day 0; Day(n, h) is h o'clock UTC on day n.
        var start = new DateTimeOffset(2026, 1, 10, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset Day(int n, int hour = 12, int minute = 0) => start.AddDays(n).AddHours(hour).AddMinutes(minute);
        var seen = Day(0, 8);
        Guid owner = Guid.NewGuid(), optedOut = Guid.NewGuid(), paused = Guid.NewGuid(), hidden = Guid.NewGuid(), bot = Guid.NewGuid(), barred = Guid.NewGuid(),
            quiet = Guid.NewGuid(), reviewed = Guid.NewGuid(), late = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            void Member(Guid id, string label, bool visible = true, bool pausedMode = false, bool isBot = false)
            {
                db.Accounts.Add(new Account { Id = id, Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active,
                    Email = $"fictional-away-{id:N}@example.test", CreatedAt = start.AddDays(-100), LastSeenAt = seen });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional " + label, AgeStatus = AgeStatus.Attested,
                    OnboardingCompletedAt = start.AddDays(-100), PublicContentUpdatedAt = start.AddDays(-1), Bot = isBot });
                db.MemberModes.Add(new MemberMode { AccountId = id, ModeId = ConnectionModeIds.Dating, Enabled = true, Visible = visible, PausedAt = pausedMode ? start : null,
                    About = "Fictional words.", UpdatedAt = start });
            }
            Member(owner, "away"); Member(optedOut, "opted out"); Member(paused, "paused", pausedMode: true); Member(hidden, "hidden", visible: false);
            Member(bot, "bot", isBot: true); Member(barred, "suspended"); Member(quiet, "quiet hours"); Member(reviewed, "reviewed"); Member(late, "late");
            db.NotificationSettings.Add(new NotificationSettings { AccountId = late, InactivityReminders = false, UpdatedAt = start });
            db.NotificationSettings.Add(new NotificationSettings { AccountId = optedOut, InactivityReminders = false, UpdatedAt = start });
            db.NotificationSettings.Add(new NotificationSettings { AccountId = quiet, QuietFrom = new TimeOnly(23, 0), QuietUntil = new TimeOnly(1, 0), TimeZone = "UTC", UpdatedAt = start });
            db.Sanctions.Add(new Sanction { Id = Guid.NewGuid(), AccountId = barred, Kind = SanctionKind.Suspension, Reason = "Fictional suspension", StartsAt = start,
                CreatedBy = barred, CreatedByRole = AccountRole.Admin });
            // A profile review reminder five days before day 30: the inactivity one waits until 14 days after it.
            db.Notifications.Add(new Notification { Id = Guid.NewGuid(), AccountId = reviewed, Kind = NotificationKind.ProfileReminder, CreatedAt = Day(25), UpdatedAt = Day(25),
                DedupeKey = "profile-review:fictional" });
            await db.SaveChangesAsync();
        }
        await using (var db = new SwoovrDbContext(options))
            check("D545 the switch is on by default (a new settings row)", await db.NotificationSettings.Where(s => s.AccountId == quiet).Select(s => s.InactivityReminders).SingleAsync());

        var mail = new Mail();
        IConfiguration Config(bool on) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Notifications:Inactivity:Enabled"] = on ? "true" : "false", ["Profiles:Freshness:ReminderDays"] = "180" }).Build();
        async Task<int> Sweep(DateTimeOffset at, bool on = true)
        {
            await using var db = new SwoovrDbContext(options);
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton(Config(on)).BuildServiceProvider();
            return await new Notifier(services, new NoPush(), mail, NullLogger<Notifier>.Instance).InactivityRemindersAsync(at, default);
        }
        async Task<List<Notification>> Reminders(Guid who)
        {
            await using var db = new SwoovrDbContext(options);
            return await db.Notifications.AsNoTracking().Where(n => n.AccountId == who && n.Kind == NotificationKind.InactivityReminder).OrderBy(n => n.CreatedAt).ToListAsync();
        }
        string[] Keys(List<Notification> rows) => [.. rows.Select(n => n.DedupeKey!)];

        check("D545 the host switch off writes nothing", await Sweep(Day(30), on: false) == 0 && (await Reminders(owner)).Count == 0);
        check("D545 nothing on day 29, even at 23:59 UTC", await Sweep(Day(29, 23, 59)) == 0);
        await Sweep(Day(30, 0));
        var first = await Reminders(owner);
        check("D545 the 30-day reminder at 00:00 UTC on day 30, private (no actor, mode or subject)",
            first.Count == 1 && first[0] is { ActorAccountId: null, ModeId: null, SubjectId: null } && first[0].DedupeKey == InactivityPolicy.Dedupe(seen, 30));
        await Sweep(Day(30, 0, 15));
        check("D545 quiet hours wait (nothing at 00:00 or 00:15 inside 23:00 to 01:00)", (await Reminders(quiet)).Count == 0);
        await Sweep(Day(45)); await Sweep(Day(59, 23, 59));
        check("D545 after quiet hours the reminder goes", (await Reminders(quiet)).Select(n => n.CreatedAt).SequenceEqual([Day(45)]));
        check("D545 idempotent: still one until day 60", (await Reminders(owner)).Count == 1);
        foreach (var (who, what) in new[] { (optedOut, "switched off"), (paused, "with their only mode paused"), (hidden, "shown in no mode"), (bot, "an official bot"), (barred, "suspended") })
            check($"D545 no reminder to a member {what}", (await Reminders(who)).Count == 0);
        check("D545 14 days after a profile review reminder, not sooner", (await Reminders(reviewed)).Count == 1 && (await Reminders(reviewed))[0].CreatedAt >= Day(25) + InactivityPolicy.Spacing);

        await using (var db = new SwoovrDbContext(options))
        {
            var deliveries = await db.NotificationDeliveries.Where(d => d.NotificationId == first[0].Id).ToListAsync();
            check("D545 email and push follow the member's switches (email on, no push device)",
                deliveries.Any(d => d.Channel == "email" && d.Status == "sent") && deliveries.Any(d => d.Channel == "push" && d.Status == "no-device"));
            check("D545 the email names no one and no mode", mail.Body.Contains(InactivityPolicy.EmailWhat) && !mail.Body.Contains("Fictional") && !mail.Body.Contains("Dating"));
            var centre = await NotificationEndpoints.CentreAsync(db, owner, false, Day(31), default);
            check("D545 the centre shows the private line, opening the member's own profile (where Pause is)",
                centre.Items.Any(i => i.Kind == "inactivityReminder" && i.Title == InactivityPolicy.ReminderLine && i.Link == "/me/profile"));
        }

        await Sweep(Day(60));
        // The late member turns the reminders on at day 70: at 75 only the 60-day one is due, never 30 as well.
        await using (var db = new SwoovrDbContext(options))
            await db.NotificationSettings.Where(s => s.AccountId == late).ExecuteUpdateAsync(u => u.SetProperty(s => s.InactivityReminders, true));
        await Sweep(Day(75));
        check("D545 first reached at 75 days: only the 60-day reminder", Keys(await Reminders(late)).SequenceEqual([InactivityPolicy.Dedupe(seen, 60)]));
        check("D545 one 60-day reminder", Keys(await Reminders(owner)).SequenceEqual([InactivityPolicy.Dedupe(seen, 30), InactivityPolicy.Dedupe(seen, 60)]));
        await Sweep(Day(90)); await Sweep(Day(180)); await Sweep(Day(181)); await Sweep(Day(365)); await Sweep(Day(500));
        check("D545 then 90 and 180, and nothing at 365 or later",
            Keys(await Reminders(owner)).SequenceEqual(new[] { 30, 60, 90, 180 }.Select(t => InactivityPolicy.Dedupe(seen, t))));
        check("D545 every threshold once for each member (the quiet-hours member too)",
            Keys(await Reminders(quiet)).SequenceEqual(new[] { 30, 60, 90, 180 }.Select(t => InactivityPolicy.Dedupe(seen, t))));

        // Nothing changed without the member's choice.
        await using (var db = new SwoovrDbContext(options))
        {
            var modes = await db.MemberModes.AsNoTracking().Where(m => m.AccountId == owner).ToListAsync();
            check("D545 nothing paused, hidden or removed: modes and account as they were",
                modes.All(m => m.Enabled && m.Visible && m.PausedAt == null) && await db.Accounts.AnyAsync(a => a.Id == owner && a.Status == AccountStatus.Active)
                && await db.MemberModes.Where(m => m.AccountId == paused).Select(m => m.PausedAt).SingleAsync() == start);
        }

        // PR 918 review: switching the feature off drops a waiting push retry, even while the member is still away.
        var last = (await Reminders(owner))[^1];
        await using (var db = new SwoovrDbContext(options))
        {
            var device = Guid.NewGuid();
            db.NotificationDeliveries.Add(new NotificationDelivery { NotificationId = last.Id, Channel = "push", DeviceId = device, Status = "retry", Attempts = 1, At = Day(181), NextAttemptAt = Day(181) });
            await db.SaveChangesAsync();
            var sentOff = mail.Sent;
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton(Config(false)).BuildServiceProvider();
            var notifier = new Notifier(services, new NoPush(), mail, NullLogger<Notifier>.Instance);
            check("PR 918 with the switch off an inactivity reminder no longer applies", !await notifier.StillAppliesAsync(last, Day(182), default));
            await notifier.DispatchClosureAsync(last.Id, Day(182), default, retry: true);
            check("PR 918 with the switch off a waiting push retry is suppressed, never sent",
                await db.NotificationDeliveries.Where(d => d.NotificationId == last.Id && d.DeviceId == device).Select(d => d.Status).SingleAsync() == "suppressed"
                && mail.Sent == sentOff);
            await db.NotificationDeliveries.Where(d => d.NotificationId == last.Id && d.DeviceId == device).ExecuteDeleteAsync();
        }

        // Renewed activity: a waiting push retry of the last reminder is dropped, and a new absence starts over.
        await using (var db = new SwoovrDbContext(options))
        {
            db.NotificationDeliveries.Add(new NotificationDelivery { NotificationId = last.Id, Channel = "push", DeviceId = Guid.NewGuid(), Status = "retry", Attempts = 1, At = Day(181), NextAttemptAt = Day(181) });
            await db.Accounts.Where(a => a.Id == owner).ExecuteUpdateAsync(u => u.SetProperty(a => a.LastSeenAt, Day(200, 9)));
            await db.SaveChangesAsync();
        }
        var sentBefore = mail.Sent;
        await using (var db = new SwoovrDbContext(options))
        {
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton(Config(true)).BuildServiceProvider();
            await new Notifier(services, new NoPush(), mail, NullLogger<Notifier>.Instance).DispatchClosureAsync(last.Id, Day(200, 10), default, retry: true);
            check("D545 back again: a waiting push retry is suppressed, with no new email",
                await db.NotificationDeliveries.Where(d => d.NotificationId == last.Id && d.Channel == "push" && d.DeviceId != null).Select(d => d.Status).SingleAsync() == "suppressed"
                && mail.Sent == sentBefore);
        }
        await Sweep(Day(229));
        check("D545 back again: nothing new before 30 days of the new absence", (await Reminders(owner)).Count == 4);
        await Sweep(Day(230));
        check("D545 a new absence starts over at 30", (await Reminders(owner)).Count == 5 && (await Reminders(owner))[^1].DedupeKey == InactivityPolicy.Dedupe(Day(200, 9), 30));

        // The other way round: a profile review reminder waits 14 days after an inactivity reminder.
        await using (var db = new SwoovrDbContext(options))
        {
            await db.MemberProfiles.Where(p => p.AccountId == owner).ExecuteUpdateAsync(u => u.SetProperty(p => p.PublicContentUpdatedAt, start.AddDays(-10)));
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton(Config(true)).BuildServiceProvider();
            var notifier = new Notifier(services, new NoPush(), mail, NullLogger<Notifier>.Instance);
            await notifier.ProfileRemindersAsync(Day(231), default);
            check("D545 no profile review reminder within 14 days of an inactivity reminder",
                !await db.Notifications.AnyAsync(n => n.AccountId == owner && n.Kind == NotificationKind.ProfileReminder));
            await notifier.ProfileRemindersAsync(Day(245), default);
            check("D545 the profile review reminder goes once the 14 days have passed",
                await db.Notifications.CountAsync(n => n.AccountId == owner && n.Kind == NotificationKind.ProfileReminder) == 1);
        }

        await using (var db = new SwoovrDbContext(options))
        {
            var export = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == optedOut), Day(250), default));
            check("D545 the export holds the choice", export.Contains("\"remindersWhileAway\":false"));
            var ownExport = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == owner), Day(250), default));
            check("D545 the export lists the reminders (they are notifications)", ownExport.Contains("\"remindersWhileAway\":true") && ownExport.Contains("\"daysAway\":\"180\""));
            db.Accounts.Remove(await db.Accounts.SingleAsync(a => a.Id == optedOut));
            await db.SaveChangesAsync();
            check("D545 the choice goes with the account", !await db.NotificationSettings.AnyAsync(s => s.AccountId == optedOut));
        }

        // PR 918 review: 501 members waiting out their quiet hours, all away longer, can't hold back one member who isn't.
        var held = Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()).ToList();
        var free = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            void Away(Guid id, DateTimeOffset lastSeen, bool quietHours)
            {
                db.Accounts.Add(new Account { Id = id, Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active,
                    Email = $"fictional-held-{id:N}@example.test", CreatedAt = start, LastSeenAt = lastSeen });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional held", AgeStatus = AgeStatus.Attested,
                    OnboardingCompletedAt = start, PublicContentUpdatedAt = start, Bot = false });
                db.MemberModes.Add(new MemberMode { AccountId = id, ModeId = ConnectionModeIds.Dating, Enabled = true, Visible = true, About = "Fictional words.", UpdatedAt = start });
                if (quietHours) db.NotificationSettings.Add(new NotificationSettings { AccountId = id, QuietFrom = new TimeOnly(23, 0), QuietUntil = new TimeOnly(1, 0), TimeZone = "UTC", UpdatedAt = start });
            }
            for (var i = 0; i < held.Count; i++) Away(held[i], Day(1000, 0).AddSeconds(i), quietHours: true);
            Away(free, Day(1000, 2), quietHours: false);
            await db.SaveChangesAsync();
        }
        await Sweep(Day(1400, 0, 30));
        await using (var db = new SwoovrDbContext(options))
            check("PR 918 quiet hours can't fill the batch: the member after 501 held ones is reminded, the held ones wait",
                await db.Notifications.AnyAsync(n => n.AccountId == free && n.Kind == NotificationKind.InactivityReminder)
                && !await db.Notifications.AnyAsync(n => held.Contains(n.AccountId) && n.Kind == NotificationKind.InactivityReminder));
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
