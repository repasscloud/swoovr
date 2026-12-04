using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Swoovr.Api.Accounts;
using Swoovr.Api.Connections;
using Swoovr.Api.Notifications;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Messaging;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 839 (D543) on real PostgreSQL, fictional adults only: the private post-meet-up question opens for both members of an
/// accepted meet-up after its time, the sweep writes one private centre item each (never with the switch off, theirs or the
/// host's), answering closes it, one answer per member per meet-up, a running session holds it back, the answer is in the
/// author's export, survives the meet-up's deletion as ids and goes with the author's account.
/// </summary>
static class MeetupFeedbackPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        var (me, ada) = (Guid.NewGuid(), Guid.NewGuid());
        var (low, high) = me.CompareTo(ada) < 0 ? (me, ada) : (ada, me);
        var conversation = Guid.NewGuid();
        var meetup = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            foreach (var (id, name) in new[] { (me, "Fictional MFB me"), (ada, "Fictional MFB ada") })
            {
                db.Accounts.Add(new Account { Id = id, Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active,
                    Email = $"fictional-mfb-{id:N}@example.test", CreatedAt = now.AddDays(-30), LastSeenAt = now });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = name, AgeStatus = AgeStatus.Attested, OnboardingCompletedAt = now.AddDays(-30) });
            }
            await db.SaveChangesAsync();
            db.Conversations.Add(new Conversation { Id = conversation, PairLow = low, PairHigh = high, OriginModeId = ConnectionModeIds.Dating, CreatedAt = now.AddDays(-3), LastMessageAt = now.AddDays(-3) });
            await db.SaveChangesAsync();
            var message = new Message { Id = Guid.NewGuid(), ConversationId = conversation, SenderAccountId = ada, Kind = MessageKind.Meetup, Body = "", SentAt = now.AddDays(-3), MeetupId = meetup };
            db.Messages.Add(message);
            db.Meetups.Add(new Meetup { Id = meetup, ConversationId = conversation, MessageId = message.Id, ModeId = ConnectionModeIds.Dating, ProposerAccountId = ada, RecipientAccountId = me,
                Category = "coffee", Venue = "Fictional Cafe", StartsAt = now.AddHours(-5), DurationMinutes = 60, Status = MeetupStatus.Accepted, CreatedAt = now.AddDays(-3),
                AnsweredAt = now.AddDays(-2), AnsweredBy = me, AcceptedAt = now.AddDays(-2) });
            await db.SaveChangesAsync();
        }
        IConfiguration Config(bool on) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Meetups:Feedback:Enabled"] = on ? "true" : "false" }).Build();
        async Task<int> Sweep(DateTimeOffset at, bool on = true)
        {
            await using var db = new SwoovrDbContext(options);
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton(Config(on)).BuildServiceProvider();
            return await new Notifier(services, new NoPush(), new NoMail(), NullLogger<Notifier>.Instance).MeetupFeedbackAsync(at, default);
        }
        async Task<List<Notification>> Asked()
        {
            await using var db = new SwoovrDbContext(options);
            return await db.Notifications.AsNoTracking().Where(n => n.Kind == NotificationKind.MeetupFeedback && n.SubjectId == meetup).ToListAsync();
        }
        async Task<bool> Open(Guid who, DateTimeOffset at)
        {
            await using var db = new SwoovrDbContext(options);
            return (await MeetupFeedbackEndpoints.OpenForAsync(db, who, [meetup], at, enabled: true, default)).Contains(meetup);
        }

        check("D543 nothing is asked before the question opens", await Sweep(now.AddHours(-2)) == 0 && !await Open(me, now.AddHours(-2)));
        check("D543 the host switch off asks nobody", await Sweep(now, on: false) == 0 && (await Asked()).Count == 0);
        // Ada switched "After a meet-up" off; Me has a session started from the meet-up that is still running.
        var session = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            db.NotificationSettings.Add(new NotificationSettings { AccountId = ada, MeetupFeedback = false, UpdatedAt = now });
            db.MeetingSafetySessions.Add(new MeetingSafetySession { Id = session, MemberId = me, PreferredFirstName = "Fictional", StartsAt = now.AddHours(-5), FinalCheckInAt = now.AddHours(-1),
                TimeZoneId = "UTC", Status = MeetingSafetyStatus.Active, CreatedAt = now.AddHours(-6), UpdatedAt = now.AddHours(-6), MeetupId = meetup });
            await db.SaveChangesAsync();
        }
        check("D543 the question is open for both members after the meet-up", await Open(ada, now));
        check("D543 a running session started from the meet-up holds it back", !await Open(me, now));
        await Sweep(now);
        check("D543 the member's switch off: no notification for them", (await Asked()).Count == 0);
        await using (var db = new SwoovrDbContext(options))
            await db.MeetingSafetySessions.Where(s => s.Id == session).ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, MeetingSafetyStatus.HomeSafe)
                .SetProperty(s => s.ClosedAt, now).SetProperty(s => s.PurgeAfter, now.AddHours(720)));
        check("D543 once the session closed normally, it opens", await Open(me, now));
        await Sweep(now);
        await Sweep(now.AddMinutes(15));
        var asked = await Asked();
        check("D543 one private item for the member, however often the sweep runs",
            asked.Count == 1 && asked[0] is { ActorAccountId: null, ModeId: null } && asked[0].AccountId == me && asked[0].DedupeKey == MeetupFeedbackPolicy.Dedupe(meetup));
        await using (var db = new SwoovrDbContext(options))
        {
            var centre = await NotificationEndpoints.CentreAsync(db, me, false, now, default, meetupFeedback: true);
            check("D543 the centre shows the fixed line, linking to the question",
                centre.Items.Any(i => i.Kind == "meetupFeedback" && i.Title == MeetupFeedbackPolicy.PromptLine && i.Link == $"/me/meetups?feedback={meetup}"));
            db.MeetupFeedback.Add(new MeetupFeedback { Id = Guid.NewGuid(), MeetupId = meetup, AccountId = me, AboutAccountId = ada, ConversationId = conversation, ModeId = ConnectionModeIds.Dating,
                Choice = MeetupFeedbackChoice.Off, Note = "FICTIONAL PERSISTENCE NOTE", CreatedAt = now });
            await db.SaveChangesAsync();
        }
        await using (var db = new SwoovrDbContext(options))
        {
            var centre = await NotificationEndpoints.CentreAsync(db, me, false, now, default, meetupFeedback: true);
            check("D543 answered: the question and its centre item go", !await Open(me, now) && !centre.Items.Any(i => i.Kind == "meetupFeedback"));
            db.MeetupFeedback.Add(new MeetupFeedback { Id = Guid.NewGuid(), MeetupId = meetup, AccountId = me, AboutAccountId = ada, ConversationId = conversation, Choice = MeetupFeedbackChoice.Safe, CreatedAt = now });
            var second = false;
            try { await db.SaveChangesAsync(); } catch (DbUpdateException) { second = true; }
            check("D543 one answer per member per meet-up (unique)", second);
        }
        check("D543 the other member's question is their own", await Open(ada, now));
        await using (var db = new SwoovrDbContext(options))
        {
            var export = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == me), now, default));
            check("D543 the answer and the note are in the author's export", export.Contains("\"meetupFeedback\":[{\"answer\":\"off\",\"Note\":\"FICTIONAL PERSISTENCE NOTE\""));
            var theirs = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == ada), now, default));
            check("D543 never in the other member's export", !theirs.Contains("FICTIONAL PERSISTENCE NOTE") && theirs.Contains("\"afterMeetupNotifications\":false"));
        }
        // A fresh context: the export tracked the meet-up rows that the message deletion below removes.
        await using (var db = new SwoovrDbContext(options))
        {
            await db.Messages.Where(m => m.MeetupId == meetup).ExecuteDeleteAsync();
            check("D543 the answer outlives the meet-up's deletion as ids",
                await db.MeetupFeedback.AnyAsync(f => f.AccountId == me && f.MeetupId == null && f.ConversationId == conversation && f.AboutAccountId == ada)
                && await db.MeetingSafetySessions.AnyAsync(s => s.Id == session && s.MeetupId == null));
            db.Accounts.Remove(await db.Accounts.SingleAsync(a => a.Id == me));
            await db.SaveChangesAsync();
            check("D543 the answer goes with its author's account", !await db.MeetupFeedback.AnyAsync(f => f.AccountId == me));
            await db.Conversations.Where(c => c.Id == conversation).ExecuteDeleteAsync();
            await db.Notifications.Where(n => n.AccountId == ada).ExecuteDeleteAsync();
            db.Accounts.Remove(await db.Accounts.SingleAsync(a => a.Id == ada));
            await db.SaveChangesAsync();
        }
        await NeverAcceptedAndPagingAsync(options, check, now, Config(true));
        await IncidentAndRetriesAsync(options, check, now, Config(true));
        await SeveralSessionsAndSwitchOffAsync(options, check, now, Config);
    }

    /// <summary>PR 914 review round 3: with two sessions started from one meet-up, an older one still running holds the question
    /// back even after the newer one closed, and answering dismisses both sessions' own questions. With the switch turned off
    /// after the item was written, the centre hides it, a pending push retry is suppressed, and the linked session asks its own
    /// question again (as before the feature).</summary>
    private static async Task SeveralSessionsAndSwitchOffAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check, DateTimeOffset now, Func<bool, IConfiguration> config)
    {
        var (me, ada) = (Guid.NewGuid(), Guid.NewGuid());
        var (low, high) = me.CompareTo(ada) < 0 ? (me, ada) : (ada, me);
        var (conversation, meetup, older, newer) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using (var db = new SwoovrDbContext(options))
        {
            foreach (var id in new[] { me, ada })
            {
                db.Accounts.Add(new Account { Id = id, Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active,
                    Email = $"fictional-mfb-{id:N}@example.test", CreatedAt = now.AddDays(-30), LastSeenAt = now });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional MFB sessions", AgeStatus = AgeStatus.Attested, OnboardingCompletedAt = now.AddDays(-30) });
            }
            await db.SaveChangesAsync();
            db.Conversations.Add(new Conversation { Id = conversation, PairLow = low, PairHigh = high, OriginModeId = ConnectionModeIds.Friends, CreatedAt = now.AddDays(-4), LastMessageAt = now.AddDays(-4) });
            await db.SaveChangesAsync();
            var message = new Message { Id = Guid.NewGuid(), ConversationId = conversation, SenderAccountId = ada, Kind = MessageKind.Meetup, Body = "", SentAt = now.AddDays(-4) };
            db.Messages.Add(message);
            db.Meetups.Add(new Meetup { Id = meetup, ConversationId = conversation, MessageId = message.Id, ModeId = ConnectionModeIds.Friends, ProposerAccountId = ada, RecipientAccountId = me,
                Category = "coffee", Venue = "Fictional Cafe", StartsAt = now.AddHours(-6), DurationMinutes = 60, Status = MeetupStatus.Accepted, CreatedAt = now.AddDays(-4), AnsweredAt = now.AddDays(-3), AcceptedAt = now.AddDays(-3) });
            // The older session is still running; the newer one (same meet-up) closed normally.
            db.MeetingSafetySessions.AddRange(
                new MeetingSafetySession { Id = older, MemberId = me, PreferredFirstName = "Fictional", StartsAt = now.AddHours(-6), FinalCheckInAt = now.AddHours(-3),
                    TimeZoneId = "UTC", Status = MeetingSafetyStatus.Active, CreatedAt = now.AddHours(-8), UpdatedAt = now.AddHours(-8), MeetupId = meetup },
                new MeetingSafetySession { Id = newer, MemberId = me, PreferredFirstName = "Fictional", StartsAt = now.AddHours(-6), FinalCheckInAt = now.AddHours(-3),
                    TimeZoneId = "UTC", Status = MeetingSafetyStatus.HomeSafe, ClosedAt = now.AddHours(-4), PurgeAfter = now.AddHours(-4).AddHours(720), CreatedAt = now.AddHours(-7), UpdatedAt = now.AddHours(-4), MeetupId = meetup });
            await db.SaveChangesAsync();
        }
        async Task<bool> Open(bool on = true)
        {
            await using var db = new SwoovrDbContext(options);
            return (await MeetupFeedbackEndpoints.OpenForAsync(db, me, [meetup], now, on, default)).Contains(meetup);
        }
        check("PR 914 an older linked session still running holds the question back after a newer one closed", !await Open());
        await using (var db = new SwoovrDbContext(options))
        {
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton(config(true)).BuildServiceProvider();
            await new Notifier(services, new NoPush(), new NoMail(), NullLogger<Notifier>.Instance).MeetupFeedbackAsync(now, default);
            check("PR 914 so the sweep doesn't ask the member yet", !await db.Notifications.AnyAsync(n => n.AccountId == me && n.SubjectId == meetup));
            await db.MeetingSafetySessions.Where(s => s.Id == older).ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, MeetingSafetyStatus.Ended)
                .SetProperty(s => s.ClosedAt, now.AddHours(-1)).SetProperty(s => s.PurgeAfter, now.AddHours(-1).AddHours(720)));
        }
        check("PR 914 once every linked session closed normally, it opens", await Open());
        await using (var db = new SwoovrDbContext(options))
            await db.MeetingSafetySessions.Where(s => s.Id == older).ExecuteUpdateAsync(u => u.SetProperty(s => s.AfterPromptDismissedAt, now));
        check("PR 914 a dismissed question on the older session keeps it away, though the newer one is untouched", !await Open());
        await using (var db = new SwoovrDbContext(options))
            await db.MeetingSafetySessions.Where(s => s.Id == older).ExecuteUpdateAsync(u => u.SetProperty(s => s.AfterPromptDismissedAt, (DateTimeOffset?)null));
        check("PR 914 the switch off: closed for every caller", await Open() && !await Open(on: false));
        // The sweep wrote the item and its push was asked to retry; then the host switch is turned off.
        Guid question;
        await using (var db = new SwoovrDbContext(options))
        {
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton(config(true)).BuildServiceProvider();
            await new Notifier(services, new NoPush(), new NoMail(), NullLogger<Notifier>.Instance).MeetupFeedbackAsync(now, default);
            question = await db.Notifications.Where(n => n.AccountId == me && n.Kind == NotificationKind.MeetupFeedback && n.SubjectId == meetup).Select(n => n.Id).SingleAsync();
            await db.NotificationDeliveries.Where(d => d.NotificationId == question).ExecuteDeleteAsync();
            await db.Notifications.Where(n => n.Id == question).ExecuteUpdateAsync(u => u.SetProperty(n => n.ReadAt, (DateTimeOffset?)null));
            db.NotificationDeliveries.Add(new NotificationDelivery { NotificationId = question, Channel = "push", Status = "retry", At = now.AddMinutes(-10), Attempts = 1, NextAttemptAt = now.AddMinutes(-1) });
            await db.SaveChangesAsync();
            check("PR 914 with the switch on the centre shows it", (await NotificationEndpoints.CentreAsync(db, me, false, now, default, meetupFeedback: true)).Items.Any(i => i.Kind == "meetupFeedback"));
            check("PR 914 with the switch off the centre hides it", !(await NotificationEndpoints.CentreAsync(db, me, false, now, default, meetupFeedback: false)).Items.Any(i => i.Kind == "meetupFeedback"));
        }
        await using (var db = new SwoovrDbContext(options))
        {
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton(config(false)).BuildServiceProvider();
            var notifier = new Notifier(services, new NoPush(), new NoMail(), NullLogger<Notifier>.Instance);
            check("PR 914 with the switch off the question no longer applies", !await notifier.StillAppliesAsync(await db.Notifications.SingleAsync(n => n.Id == question), now, default));
            await notifier.DispatchClosureAsync(question, now, default, retry: true);
            check("PR 914 its pending push retry is suppressed, never sent",
                await db.NotificationDeliveries.AsNoTracking().Where(d => d.NotificationId == question && d.Channel == "push").Select(d => d.Status).ToListAsync() is [ "suppressed" ]);
            var sessions = await db.MeetingSafetySessions.AsNoTracking().Where(s => s.MeetupId == meetup).ToListAsync();
            check("PR 914 with the switch off the linked sessions ask their own question again",
                sessions.Count == 2 && sessions.All(s => MeetingSafetyPolicy.AfterPrompt(s, now, meetupAsks: false) && !MeetingSafetyPolicy.AfterPrompt(s, now, meetupAsks: true)));
        }
        await using (var db = new SwoovrDbContext(options))
        {
            await db.Notifications.Where(n => n.AccountId == me || n.AccountId == ada).ExecuteDeleteAsync();
            await db.MeetingSafetySessions.Where(s => s.MemberId == me).ExecuteDeleteAsync();
            await db.Conversations.Where(c => c.Id == conversation).ExecuteDeleteAsync();
            await db.Accounts.Where(a => a.Id == me || a.Id == ada).ExecuteDeleteAsync();
        }
    }

    /// <summary>PR 914 review round 2: a linked session that had a help request or a missed check-in keeps the question away even
    /// after expiry overwrote its status; and a push retry is never sent for a question already answered, or for any
    /// notification the member has read.</summary>
    private static async Task IncidentAndRetriesAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check, DateTimeOffset now, IConfiguration config)
    {
        var (me, ada) = (Guid.NewGuid(), Guid.NewGuid());
        var (low, high) = me.CompareTo(ada) < 0 ? (me, ada) : (ada, me);
        var (conversation, incident, answered) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var session = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            foreach (var id in new[] { me, ada })
            {
                db.Accounts.Add(new Account { Id = id, Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active,
                    Email = $"fictional-mfb-{id:N}@example.test", CreatedAt = now.AddDays(-30), LastSeenAt = now });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional MFB incident", AgeStatus = AgeStatus.Attested, OnboardingCompletedAt = now.AddDays(-30) });
            }
            await db.SaveChangesAsync();
            db.Conversations.Add(new Conversation { Id = conversation, PairLow = low, PairHigh = high, OriginModeId = ConnectionModeIds.Friends, CreatedAt = now.AddDays(-4), LastMessageAt = now.AddDays(-4) });
            await db.SaveChangesAsync();
            foreach (var (id, starts) in new[] { (incident, now.AddHours(-30)), (answered, now.AddHours(-6)) })
            {
                var message = new Message { Id = Guid.NewGuid(), ConversationId = conversation, SenderAccountId = ada, Kind = MessageKind.Meetup, Body = "", SentAt = now.AddDays(-4) };
                db.Messages.Add(message);
                db.Meetups.Add(new Meetup { Id = id, ConversationId = conversation, MessageId = message.Id, ModeId = ConnectionModeIds.Friends, ProposerAccountId = ada, RecipientAccountId = me,
                    Category = "coffee", Venue = "Fictional Cafe", StartsAt = starts, DurationMinutes = 60, Status = MeetupStatus.Accepted, CreatedAt = now.AddDays(-4), AnsweredAt = now.AddDays(-3), AcceptedAt = now.AddDays(-3) });
            }
            // A missed check-in, then expiry 24 hours after the final check-in: the status now reads Expired.
            db.MeetingSafetySessions.Add(new MeetingSafetySession { Id = session, MemberId = me, PreferredFirstName = "Fictional", StartsAt = now.AddHours(-30), FinalCheckInAt = now.AddHours(-29),
                TimeZoneId = "UTC", Status = MeetingSafetyStatus.Expired, ClosedAt = now.AddHours(-5), PurgeAfter = now.AddHours(-5).AddHours(720), CreatedAt = now.AddHours(-31), UpdatedAt = now.AddHours(-5), MeetupId = incident });
            await db.SaveChangesAsync();
            db.MeetingSafetyEvents.Add(new MeetingSafetyEvent { SessionId = session, Kind = "missed-check-in", At = now.AddHours(-28) });
            await db.SaveChangesAsync();
        }
        await using (var db = new SwoovrDbContext(options))
        {
            var open = await MeetupFeedbackEndpoints.OpenForAsync(db, me, [incident, answered], now, enabled: true, default);
            check("PR 914 a missed check-in keeps the question away after expiry", !open.Contains(incident) && open.Contains(answered));
            check("PR 914 so does a help request", !MeetupFeedbackPolicy.SessionAllows(new MeetingSafetySession { Status = MeetingSafetyStatus.Expired, ClosedAt = now }, incident: true));
        }
        // The answered meet-up's question had a push the provider asked to retry; a read message notification too.
        var (question, message2) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var db = new SwoovrDbContext(options))
        {
            db.Notifications.AddRange(
                new Notification { Id = question, AccountId = me, Kind = NotificationKind.MeetupFeedback, SubjectId = answered, CreatedAt = now.AddMinutes(-10), UpdatedAt = now.AddMinutes(-10), DedupeKey = MeetupFeedbackPolicy.Dedupe(answered) },
                new Notification { Id = message2, AccountId = me, Kind = NotificationKind.Message, ActorAccountId = ada, SubjectId = conversation, CreatedAt = now.AddMinutes(-10), UpdatedAt = now.AddMinutes(-10), ReadAt = now.AddMinutes(-5) });
            await db.SaveChangesAsync();
            db.NotificationDeliveries.AddRange(
                new NotificationDelivery { NotificationId = question, Channel = "push", Status = "retry", At = now.AddMinutes(-10), Attempts = 1, NextAttemptAt = now.AddMinutes(-1) },
                new NotificationDelivery { NotificationId = message2, Channel = "push", Status = "retry", At = now.AddMinutes(-10), Attempts = 1, NextAttemptAt = now.AddMinutes(-1) });
            db.MeetupFeedback.Add(new MeetupFeedback { Id = Guid.NewGuid(), MeetupId = answered, AccountId = me, AboutAccountId = ada, ConversationId = conversation, ModeId = ConnectionModeIds.Friends, Choice = MeetupFeedbackChoice.Safe, CreatedAt = now });
            await db.SaveChangesAsync();
        }
        await using (var db = new SwoovrDbContext(options))
        {
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton(config).BuildServiceProvider();
            var notifier = new Notifier(services, new NoPush(), new NoMail(), NullLogger<Notifier>.Instance);
            check("PR 914 an answered question no longer applies", !await notifier.StillAppliesAsync(await db.Notifications.SingleAsync(n => n.Id == question), now, default));
            foreach (var id in new[] { question, message2 }) await notifier.DispatchClosureAsync(id, now, default, retry: true);
            var statuses = await db.NotificationDeliveries.AsNoTracking().Where(d => (d.NotificationId == question || d.NotificationId == message2) && d.Channel == "push").Select(d => d.Status).ToListAsync();
            check("PR 914 their due push retries are suppressed, never sent", statuses.Count == 2 && statuses.All(x => x == "suppressed"));
            await db.NotificationDeliveries.Where(d => d.NotificationId == question && d.Channel == "push").ExecuteUpdateAsync(u => u.SetProperty(d => d.Status, "retry").SetProperty(d => d.NextAttemptAt, now.AddHours(1)));
            await Notifier.SuppressPendingAsync(db, db.Notifications.Where(n => n.Id == question), default);
            check("PR 914 handling suppresses a retry that isn't due yet", await db.NotificationDeliveries.AnyAsync(d => d.NotificationId == question && d.Channel == "push" && d.Status == "suppressed" && d.NextAttemptAt == null));
        }
        await using (var db = new SwoovrDbContext(options))
        {
            await db.Notifications.Where(n => n.AccountId == me || n.AccountId == ada).ExecuteDeleteAsync();
            await db.MeetingSafetySessions.Where(x => x.Id == session).ExecuteDeleteAsync();
            await db.Conversations.Where(c => c.Id == conversation).ExecuteDeleteAsync();
            await db.Accounts.Where(a => a.Id == me || a.Id == ada).ExecuteDeleteAsync();
        }
    }

    /// <summary>PR 914 review: an invitation never accepted asks nothing, even once a disconnect called it off after its start; and
    /// a full page of meet-ups that stay skipped (both members hid the chat) can't keep a newer one from being asked.</summary>
    private static async Task NeverAcceptedAndPagingAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check, DateTimeOffset now, IConfiguration config)
    {
        var people = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        Guid Pair(SwoovrDbContext db, Guid a, Guid b, DateTimeOffset? closed = null)
        {
            var (low, high) = a.CompareTo(b) < 0 ? (a, b) : (b, a);
            var id = Guid.NewGuid();
            db.Conversations.Add(new Conversation { Id = id, PairLow = low, PairHigh = high, OriginModeId = ConnectionModeIds.Friends, CreatedAt = now.AddDays(-4), LastMessageAt = now.AddDays(-4),
                ClosedAt = closed, ClosedReason = closed is null ? null : ClosedReasons.Disconnected });
            return id;
        }
        void Plan(SwoovrDbContext db, Guid conversation, Guid from, Guid to, DateTimeOffset starts, MeetupStatus status, DateTimeOffset? answered, DateTimeOffset? accepted, Guid? id = null)
        {
            var message = new Message { Id = Guid.NewGuid(), ConversationId = conversation, SenderAccountId = from, Kind = MessageKind.Meetup, Body = "", SentAt = now.AddDays(-4) };
            db.Messages.Add(message);
            db.Meetups.Add(new Meetup { Id = id ?? Guid.NewGuid(), ConversationId = conversation, MessageId = message.Id, ModeId = ConnectionModeIds.Friends, ProposerAccountId = from, RecipientAccountId = to,
                Category = "coffee", Venue = "Fictional Cafe", StartsAt = starts, DurationMinutes = 60, Status = status, CreatedAt = now.AddDays(-4), AnsweredAt = answered, AcceptedAt = accepted });
        }
        var (never, fresh) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var db = new SwoovrDbContext(options))
        {
            foreach (var id in people)
            {
                db.Accounts.Add(new Account { Id = id, Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active,
                    Email = $"fictional-mfb-{id:N}@example.test", CreatedAt = now.AddDays(-30), LastSeenAt = now });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional MFB page", AgeStatus = AgeStatus.Attested, OnboardingCompletedAt = now.AddDays(-30) });
            }
            await db.SaveChangesAsync();
            // An invitation never answered, called off by a disconnect an hour ago (after its start): the call-off wrote answered_at.
            Plan(db, Pair(db, people[0], people[1], closed: now.AddHours(-1)), people[0], people[1], now.AddHours(-6), MeetupStatus.Cancelled, now.AddHours(-1), null, never);
            // 500 older accepted meet-ups in a chat both members hid: each stays a candidate and is skipped every time.
            var hidden = Pair(db, people[2], people[3]);
            for (var i = 0; i < 500; i++) Plan(db, hidden, people[2], people[3], now.AddDays(-10).AddMinutes(i), MeetupStatus.Accepted, now.AddDays(-11), now.AddDays(-11));
            db.ConversationHides.AddRange(new ConversationHide { ConversationId = hidden, AccountId = people[2], HiddenAt = now }, new ConversationHide { ConversationId = hidden, AccountId = people[3], HiddenAt = now });
            // One newer accepted meet-up in a chat they still list.
            Plan(db, Pair(db, people[2], people[1]), people[2], people[1], now.AddHours(-5), MeetupStatus.Accepted, now.AddDays(-1), now.AddDays(-1), fresh);
            await db.SaveChangesAsync();
        }
        await using (var db = new SwoovrDbContext(options))
        {
            // The persistence run disables pooling, and the sweep below walks 500 skipped meet-ups: hold one connection open
            // rather than opening thousands (a dropped handshake under load failed the run).
            await db.Database.OpenConnectionAsync();
            check("PR 914 an invitation never accepted asks nothing, even called off after its start",
                !(await MeetupFeedbackEndpoints.OpenForAsync(db, people[1], [never], now, enabled: true, default)).Contains(never));
            await using var services = new ServiceCollection().AddSingleton(db).AddSingleton(config).BuildServiceProvider();
            await new Notifier(services, new NoPush(), new NoMail(), NullLogger<Notifier>.Instance).MeetupFeedbackAsync(now, default);
            var asked = await db.Notifications.AsNoTracking().Where(n => n.Kind == NotificationKind.MeetupFeedback && people.Contains(n.AccountId)).Select(n => new { n.AccountId, n.SubjectId }).ToListAsync();
            check("PR 914 the sweep pages past 500 skipped meet-ups to a newer one", asked.Count == 2 && asked.All(a => a.SubjectId == fresh));
        }
        await using (var db = new SwoovrDbContext(options))
        {
            await db.Notifications.Where(n => people.Contains(n.AccountId)).ExecuteDeleteAsync();
            await db.Conversations.Where(c => people.Contains(c.PairLow)).ExecuteDeleteAsync();
            await db.Accounts.Where(a => people.Contains(a.Id)).ExecuteDeleteAsync();
        }
    }

    private sealed class NoMail : IEmailSender
    {
        public Task<bool> SendAsync(EmailMessage message, CancellationToken token) => Task.FromResult(true);
    }

    private sealed class NoPush : IPushSender
    {
        public string Kind => "simulated";
        public Task<PushOutcome> SendAsync(PushMessage message, CancellationToken token) => Task.FromResult(new PushOutcome("simulated"));
    }
}
