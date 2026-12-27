using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Messaging;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Notifications;

/// <summary>
/// Delivers notifications (#49; policy §10; D135). Every call checks, at that moment, that the person who caused it is
/// active, not suspended or terminated, and not blocked either way; that the recipient may hear about it;
/// and the recipient's switches, muted modes and quiet hours. The centre row holds ids only; deliveries record what each
/// channel did. A failure here never fails the action that caused it.
/// </summary>
public sealed class Notifier(IServiceProvider services, IPushSender push, IEmailSender email, ILogger<Notifier> log)
{
    /// <summary>Issue 355 (07-something-new, approved): never names the person or quotes a message.</summary>
    public static string NotificationHtml(EmailBranding branding, NotificationKind kind)
    {
        var what = kind switch { NotificationKind.Request => "a new request", NotificationKind.Connection => "a new connection",
            NotificationKind.ProfileReminder => "a reminder to review your profile",
            NotificationKind.InactivityReminder => InactivityPolicy.EmailWhat, NotificationKind.FoundingPlusEnding => FoundingPlus.EmailWhat, _ => "a travel reminder" };
        return EmailHtml.Page(branding, "Sign in to Swoovr to see it.", "You have " + what,
            EmailHtml.P($"You have {what} on Swoovr. Sign in to Swoovr to see it.")
            + EmailHtml.Button("Open Swoovr", branding.Member("/"))
            + EmailHtml.Small("You can change which notifications you get, or turn off emails, in Me → Notifications."),
            "You got this email because email notifications are on for your Swoovr account.");
    }

    private PushKeys Keys => services.GetRequiredService<PushKeys>();
    private SwoovrDbContext Db => services.GetRequiredService<SwoovrDbContext>();

    /// <param name="text">A message's text, used only for a lock screen when the recipient turned private previews off; never stored.</param>
    /// <param name="dedupe">A key that makes this notification happen once (reminders).</param>
    public async Task NotifyAsync(Guid recipient, NotificationKind kind, Guid? actor, string? mode, Guid? subject, DateTimeOffset now, CancellationToken cancellationToken,
        string? text = null, string? dedupe = null)
    {
        try { await DeliverAsync(recipient, kind, actor, mode, subject, now, text, dedupe, cancellationToken); }
        catch (Exception error) when (error is DbUpdateException or InvalidOperationException or HttpRequestException or IOException)
        {
            log.LogWarning("Notification {Kind} for {Account} not delivered: {Error}.", kind, recipient, error.GetType().Name);
        }
    }

    /// <summary>D213: add the centre/outbox item to the caller's closure transaction; no external send before commit.</summary>
    public async Task<Guid?> QueueClosureAsync(Guid recipient, Guid actor, Guid conversation, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!await ActiveAsync(Db, recipient, cancellationToken) || await BarredAsync(Db, recipient, now, cancellationToken)
            || !await AllowedAsync(Db, recipient, actor, now, cancellationToken)) return null;
        var notification = new Notification
        {
            Id = Guid.NewGuid(), AccountId = recipient, Kind = NotificationKind.ConversationEnded, ActorAccountId = actor, SubjectId = conversation,
            CreatedAt = now, UpdatedAt = now, DedupeKey = $"conversation-ended:{conversation}",
        };
        Db.Notifications.Add(notification);
        return notification.Id;
    }

    /// <summary>
    /// Session lock permits each device's intent/outcome to commit separately. An uncertain attempted send is never
    /// blindly repeated: it is recorded as unknown, not as delivery. A later device cannot roll back earlier progress.
    /// </summary>
    public async Task DispatchClosureAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken, bool retry = false)
    {
        const int lockNamespace = 0x53574F4F;
        var lockKey = BinaryPrimitives.ReadInt32BigEndian(SHA256.HashData(id.ToByteArray()));
        await Db.Database.OpenConnectionAsync(cancellationToken);
        var locked = false;
        try
        {
            // Also attempt unlock if cancellation races the server's successful lock acquisition.
            locked = true;
            await Db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_lock({lockNamespace}, {lockKey})", cancellationToken);
            var notification = await Db.Notifications.SingleOrDefaultAsync(n => n.Id == id && (retry || n.Kind == NotificationKind.ConversationEnded), cancellationToken);
            if (notification is null || !retry && await Db.NotificationDeliveries.AnyAsync(d => d.NotificationId == id && d.Channel == "dispatch" && d.Status == "complete", cancellationToken)) return;
            // PR 912 review round 4 (D542), generalised in PR 914 review: DeliverAsync's single pre-send recheck never retries a
            // notification the member has handled (read it, or settled it in its feature); due retries fall through to suppressed below.
            await DeliverAsync(notification.AccountId, notification.Kind, notification.ActorAccountId, notification.ModeId, notification.SubjectId, now, null,
                notification.DedupeKey, cancellationToken, notification, retry);
            // A due retry that was not attempted is now suppressed/unavailable, not an endless retry loop.
            if (retry) await Db.NotificationDeliveries.Where(d => d.NotificationId == id && d.Status == "retry" && d.NextAttemptAt <= now)
                .ExecuteUpdateAsync(u => u.SetProperty(d => d.Status, "suppressed").SetProperty(d => d.NextAttemptAt, (DateTimeOffset?)null), cancellationToken);
            if (!await Db.NotificationDeliveries.AnyAsync(d => d.NotificationId == id && d.Channel == "dispatch" && d.Status == "complete", cancellationToken))
                Record(Db, notification, "dispatch", "complete", null, now);
            await Db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception error) when (error is DbUpdateException or InvalidOperationException or HttpRequestException or IOException)
        {
            Db.ChangeTracker.Clear();
            log.LogWarning("Closure notification {Id} remains queued after {Error}.", id, error.GetType().Name);
        }
        finally
        {
            try
            {
                if (locked)
                {
                    using var release = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await Db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock({lockNamespace}, {lockKey})", release.Token);
                }
            }
            finally { await Db.Database.CloseConnectionAsync(); }
        }
    }

    /// <summary>
    /// Whether a notification's feature still wants it delivered. A profile reminder stops once the member updated their
    /// profile (D542); the post-meet-up question once it's answered, dismissed or closed, or the feature is switched off (D543);
    /// an inactivity reminder once the member has used Swoovr again or the feature is switched off (D545; PR 918 review: a queued
    /// push retry must not outlive the Privacy Notice gate). Every other kind applies.
    /// </summary>
    public async Task<bool> StillAppliesAsync(Notification notification, DateTimeOffset now, CancellationToken cancellationToken) => notification.Kind switch
    {
        NotificationKind.ProfileReminder => !ProfileFreshness.Handled(notification.CreatedAt,
            await Db.MemberProfiles.Where(p => p.AccountId == notification.AccountId).Select(p => p.PublicContentUpdatedAt).SingleOrDefaultAsync(cancellationToken), notification.DedupeKey),
        NotificationKind.InactivityReminder => services.GetRequiredService<IConfiguration>().GetValue<bool>(InactivityPolicy.Switch)
            && !InactivityPolicy.Handled(notification.CreatedAt,
            await Db.Accounts.Where(a => a.Id == notification.AccountId).Select(a => (DateTimeOffset?)a.LastSeenAt).SingleOrDefaultAsync(cancellationToken)),
        // D562: only while the founding membership and its free Plus last.
        NotificationKind.FoundingPlusEnding => await Db.MemberProfiles.AnyAsync(p => p.AccountId == notification.AccountId && p.FoundingMember && p.FoundingPlusEndsAt > now, cancellationToken),
        NotificationKind.MeetupFeedback => notification.SubjectId is { } meetup
            && (await Connections.MeetupFeedbackEndpoints.OpenForAsync(Db, notification.AccountId, [meetup], now,
                Connections.MeetupFeedbackEndpoints.Enabled(services.GetRequiredService<IConfiguration>()), cancellationToken)).Contains(meetup),
        _ => true,
    };

    /// <summary>PR 914 review: once a notification is handled, its pending push retries are suppressed, not left waiting.</summary>
    public static Task<int> SuppressPendingAsync(SwoovrDbContext db, IQueryable<Notification> handled, CancellationToken cancellationToken) =>
        db.NotificationDeliveries.Where(d => d.Status == "retry" && handled.Any(n => n.Id == d.NotificationId))
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.Status, "suppressed").SetProperty(d => d.NextAttemptAt, (DateTimeOffset?)null), cancellationToken);

    private async Task SendClosureDeviceAsync(Notification notification, PushDevice device, string title, string body, string link,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var prior = await Db.NotificationDeliveries.SingleOrDefaultAsync(d => d.NotificationId == notification.Id && d.Channel == "push" && d.DeviceId == device.Id, cancellationToken);
        if (prior is not null)
        {
            if (prior.Status == "attempting")
            {
                prior.Status = "unknown";
                await Db.SaveChangesAsync(cancellationToken);
            }
            if (prior.Status != "retry" || prior.NextAttemptAt > now || prior.Attempts >= 3) return;
        }
        // Durable intent precedes the external side effect, so a crash after provider acceptance cannot cause blind resend.
        var delivery = prior ?? new NotificationDelivery { NotificationId = notification.Id, Channel = "push", DeviceId = device.Id, At = now };
        if (prior is null) Db.NotificationDeliveries.Add(delivery);
        delivery.Status = "attempting"; delivery.Attempts = (delivery.Attempts ?? 0) + 1; delivery.AttemptId ??= Guid.NewGuid(); delivery.NextAttemptAt = null;
        await Db.SaveChangesAsync(cancellationToken);
        try
        {
            var accepted = await SendProtectedAsync(device, title, body, link, notification.Kind == NotificationKind.Account, delivery.AttemptId.Value, cancellationToken);
            delivery.Status = accepted.Status;
            if (accepted.Status == "retry")
            {
                var delay = accepted.RetryAfter ?? TimeSpan.FromMinutes(1);
                if (delivery.Attempts >= 3) delivery.Status = "failed";
                else if (delay > TimeSpan.FromDays(1)) delivery.Status = "deferred"; // Never retry sooner than a long provider Retry-After.
                else delivery.NextAttemptAt = now + (delay < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : delay);
            }
            if (accepted.InvalidToken)
                await Db.PushDevices.Where(d => d.Id == device.Id && d.Token == device.Token)
                    .ExecuteUpdateAsync(u => u.SetProperty(d => d.InvalidatedAt, now).SetProperty(d => d.TokenCipher, (byte[]?)null).SetProperty(d => d.TokenKeyVersion, (int?)null), cancellationToken);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException)
        {
            delivery.Status = "unknown";
            log.LogWarning("Closure push {Id} to device {Device} has an unknown provider outcome ({Error}).", notification.Id, device.Id, error.GetType().Name);
        }
        using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Db.SaveChangesAsync(persist.Token);
    }

    private async Task<PushOutcome> SendProtectedAsync(PushDevice device, string title, string body, string link, bool highPriority, Guid attempt, CancellationToken cancellationToken)
    {
        if (device.InvalidatedAt is not null || device.TokenCipher is null || device.TokenKeyVersion is not { } version || Keys.Protector is not { } protector) return new("unavailable");
        string token;
        try { token = protector.Unprotect(device.Id, device.AccountId, device.Platform, version, device.TokenCipher); }
        catch (CryptographicException) { log.LogWarning("Push token for device {Device} could not be opened; no send attempted.", device.Id); return new("key-unavailable"); }
        return await push.SendAsync(new PushMessage(device.Id, device.Platform, token, title, body, link, highPriority) { AttemptId = attempt }, cancellationToken);
    }

    private async Task DeliverAsync(Guid recipient, NotificationKind kind, Guid? actor, string? mode, Guid? subject, DateTimeOffset now, string? text, string? dedupe,
        CancellationToken cancellationToken, Notification? prepared = null, bool retry = false)
    {
        var db = Db;
        // D506 (#764): nobody reads a bot's notifications; its answer comes from the responder, not a notice.
        if(kind==NotificationKind.Message&&await db.MemberProfiles.AnyAsync(p=>p.AccountId==recipient&&p.Bot,cancellationToken))return;
        if(kind==NotificationKind.Message&&!await Swoovr.Api.Connections.BetaMessageAudience.AllowsAsync(services,recipient,cancellationToken))return;
        // PR 912 review rounds 4 and 6 (D542), generalised in PR 914 review: the one pre-send recheck for every kind, first
        // delivery or retry. A notification whose feature says it no longer applies (StillAppliesAsync), or a retry for one the
        // member has read, is settled and never pushed or emailed.
        if (prepared is not null && (retry && prepared.ReadAt is not null || !await StillAppliesAsync(prepared, now, cancellationToken)))
        {
            prepared.ReadAt ??= now;
            if (!await db.NotificationDeliveries.AnyAsync(d => d.NotificationId == prepared.Id && d.Channel == "push" && d.DeviceId == null, cancellationToken))
                Record(db, prepared, "push", NotificationPolicy.Suppressed, null, now);
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        var settings = await SettingsAsync(db, recipient, cancellationToken);
        // D554: each mode's push and email switches (a row exists only while one is off).
        // PR 924 review: untracked, so a change between two deliveries in one sweep (the worker shares a context) is honoured.
        var off = await ModeChannelsAsync(db, recipient, cancellationToken);
        IReadOnlyCollection<string> about = mode is null ? [] : [mode];
        // PR 787 review: a Swoovr team reply has no actor (it reads as the team), but its chat's other participant (the bot) decides
        // eligibility like any sender: mutes, blocks and the other account's standing, on first delivery and on every retry.
        var participant = actor ?? await TeamReplyParticipantAsync(db, recipient, kind, subject, cancellationToken);
        var muteSender = participant;
        if (kind is NotificationKind.Message or NotificationKind.ConversationEnded && muteSender is { } sender && off.Count > 0)
        {
            // A conversation is shared across modes (D143): a channel is off only when it is off in every mode connecting the pair
            // (D554: decided per channel, so the member hears once on a channel if any of those modes allows it).
            var (low, high) = ConnectionRequest.Pair(recipient, sender);
            var closureAt = prepared?.CreatedAt ?? now;
            var modes = await db.ConnectionRequests.Where(r => r.PairLow == low && r.PairHigh == high && (r.Status == ConnectionRequestStatus.Accepted || kind == NotificationKind.ConversationEnded && r.Status == ConnectionRequestStatus.Disconnected && r.EndedAt == closureAt))
                .Select(r => r.ModeId).Distinct().ToListAsync(cancellationToken);
            about = modes;
        }
        var decision = NotificationPolicy.Decide(new NotificationFacts(kind,
            await ActiveAsync(db, recipient, cancellationToken), await BarredAsync(db, recipient, now, cancellationToken),
            participant is not null, participant is not { } a || await AllowedAsync(db, recipient, a, now, cancellationToken),
            NotificationPolicy.KindOn(settings, kind), NotificationPolicy.ChannelOff(about, m => off.TryGetValue(m, out var row) && !row.Push),
            NotificationPolicy.InQuietHours(settings, now), settings.Push, settings.Email,
            // D516 (issue 817): online means a live messaging connection on this API instance (none is registered in the worker).
            kind == NotificationKind.Message && services.GetService<Swoovr.Api.Connections.MessagesConnections>()?.IsOnline(recipient) == true,
            NotificationPolicy.ChannelOff(about, m => off.TryGetValue(m, out var row) && !row.Email)));
        if (!decision.Centre)
        {
            if (prepared is not null)
            {
                if (!await db.NotificationDeliveries.AnyAsync(d => d.NotificationId == prepared.Id && d.Channel == "push" && d.DeviceId == null, cancellationToken))
                    Record(db, prepared, "push", NotificationPolicy.Suppressed, null, now);
                await db.SaveChangesAsync(cancellationToken);
            }
            return;
        }

        // Unread messages from one conversation collapse into one item; only the first is pushed.
        if (prepared is null && kind == NotificationKind.Message && subject is not null
            // PR 787 review: only messages from the same sender collapse, so a Swoovr team reply (no actor) never merges into the bot's.
            && await db.Notifications.SingleOrDefaultAsync(n => n.AccountId == recipient && n.Kind == kind && n.SubjectId == subject && n.ReadAt == null && n.ActorAccountId == actor, cancellationToken) is { } open)
        {
            (open.Count, open.UpdatedAt) = (open.Count + 1, now);
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        Notification notification;
        if (prepared is not null) notification = prepared;
        else
        {
            if (dedupe is not null && await db.Notifications.AnyAsync(n => n.AccountId == recipient && n.DedupeKey == dedupe, cancellationToken)) return;
            notification = new Notification
            {
                Id = Guid.NewGuid(), AccountId = recipient, Kind = kind, ActorAccountId = actor, ModeId = mode, SubjectId = subject, CreatedAt = now, UpdatedAt = now,
                DedupeKey = dedupe,
            };
            db.Notifications.Add(notification);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) when (dedupe is not null)
            {
                db.ChangeTracker.Clear();
                return;
            }
        }

        var link = await NotificationLinks.ForAsync(db, notification, cancellationToken);
        if (decision.Push == NotificationPolicy.Send)
        {
            var devices = await db.PushDevices.Where(d => d.AccountId == recipient && d.InvalidatedAt == null && d.TokenCipher != null).ToListAsync(cancellationToken);
            if (devices.Count == 0)
            {
                if (prepared is null || !await db.NotificationDeliveries.AnyAsync(d => d.NotificationId == notification.Id && d.Channel == "push" && d.DeviceId == null, cancellationToken))
                    Record(db, notification, "push", "no-device", null, now);
            }
            else
            {
                var name = actor is { } who ? await db.MemberProfiles.Where(p => p.AccountId == who).Select(p => p.DisplayName).SingleOrDefaultAsync(cancellationToken)
                    // D510: a message with no sender is a Swoovr team reply in a bot chat, never the bot.
                    : kind == NotificationKind.Message ? BotHandoffPolicy.TeamName : null;
                var nameMode = mode ?? (kind == NotificationKind.Message && subject is { } conversationId
                    ? await db.Conversations.Where(c => c.Id == conversationId).Select(c => c.OriginModeId).SingleOrDefaultAsync(cancellationToken) : null);
                if (actor is { } named && nameMode is not null)
                {
                    var alias = await db.MemberModes.Where(m => m.AccountId == named && m.ModeId == nameMode).Select(m => m.DisplayName).SingleOrDefaultAsync(cancellationToken);
                    name = ModePrivacy.DisplayName(alias, name);
                }
                var label = mode is null ? null : await db.ConnectionModes.Where(m => m.Id == mode).Select(m => m.Label).SingleOrDefaultAsync(cancellationToken);
                var place = kind == NotificationKind.Travel && subject is { } trip ? await NotificationLinks.PlaceAsync(db, trip, cancellationToken) : null;
                var (title, body) = NotificationPolicy.Push(kind, settings.PrivatePreviews, name, label, text, place);
                foreach (var device in devices)
                {
                    await SendClosureDeviceAsync(notification, device, title, body, link, now, cancellationToken);
                }
            }
        }
        else if (decision.Push != NotificationPolicy.NotForKind
            && (prepared is null || !await db.NotificationDeliveries.AnyAsync(d => d.NotificationId == notification.Id && d.Channel == "push" && d.DeviceId == null, cancellationToken)))
            Record(db, notification, "push", decision.Push, null, now);

        if (prepared is not null && await db.NotificationDeliveries.AnyAsync(d => d.NotificationId == notification.Id && d.Channel == "email", cancellationToken)) { /* Retry never repeats email. */ }
        else if (decision.Email == NotificationPolicy.Send)
        {
            var address = await db.Accounts.Where(x => x.Id == recipient).Select(x => x.Email).SingleOrDefaultAsync(cancellationToken);
            if (address is null) Record(db, notification, "email", "no-address", null, now);
            else
            {
                var (subjectLine, body) = NotificationPolicy.Email(kind);
                // Issue 355 (07-something-new, approved): never names the person or quotes a message.
                var configuration = services.GetRequiredService<IConfiguration>();
                var html = NotificationHtml(EmailBranding.Read(key => configuration[key]), kind);
                Record(db, notification, "email", await email.SendAsync(new EmailMessage(address, subjectLine, body, html), cancellationToken) ? "sent" : "failed", null, now);
            }
        }
        else if (decision.Email != NotificationPolicy.NotForKind) Record(db, notification, "email", decision.Email, null, now);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static void Record(SwoovrDbContext db, Notification notification, string channel, string status, Guid? device, DateTimeOffset now) =>
        db.NotificationDeliveries.Add(new NotificationDelivery { NotificationId = notification.Id, Channel = channel, Status = status, DeviceId = device, At = now });

    /// <summary>The member's settings, or the defaults when they never saved any.</summary>
    /// <summary>D554: the recipient's per-mode channel rows, read fresh (untracked) for every delivery (PR 924 review).</summary>
    public static Task<Dictionary<string, NotificationModeMute>> ModeChannelsAsync(SwoovrDbContext db, Guid account, CancellationToken cancellationToken) =>
        db.NotificationModeMutes.AsNoTracking().Where(m => m.AccountId == account).ToDictionaryAsync(m => m.ModeId, cancellationToken);

    public static async Task<NotificationSettings> SettingsAsync(SwoovrDbContext db, Guid account, CancellationToken cancellationToken) =>
        await db.NotificationSettings.AsNoTracking().SingleOrDefaultAsync(s => s.AccountId == account, cancellationToken) ?? new NotificationSettings { AccountId = account };

    private static Task<bool> ActiveAsync(SwoovrDbContext db, Guid account, CancellationToken cancellationToken) =>
        db.Accounts.AnyAsync(a => a.Id == account && a.Status == AccountStatus.Active, cancellationToken);

    /// <summary>Suspended or terminated right now (D325); warnings and restrictions bar nothing here.</summary>
    public static Task<bool> BarredAsync(SwoovrDbContext db, Guid account, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.Sanctions.AnyAsync(s => s.AccountId == account && s.LiftedAt == null && s.StartsAt <= now && (s.EndsAt == null || s.EndsAt > now)
            && (s.Kind == SanctionKind.Suspension || s.Kind == SanctionKind.Termination), cancellationToken);

    /// <summary>
    /// D510: a message notification with no actor is a Swoovr team reply in a bot chat; the chat's other participant (the bot)
    /// stands in for the sender when deciding whether the member may still get it. Null for anything else.
    /// </summary>
    public static async Task<Guid?> TeamReplyParticipantAsync(SwoovrDbContext db, Guid recipient, NotificationKind kind, Guid? subject, CancellationToken cancellationToken) =>
        kind == NotificationKind.Message && subject is { } chat
            ? await db.Conversations.Where(c => c.Id == chat && (c.PairLow == recipient || c.PairHigh == recipient))
                .Select(c => (Guid?)(c.PairLow == recipient ? c.PairHigh : c.PairLow)).SingleOrDefaultAsync(cancellationToken)
            : null;

    /// <summary>The person who caused it is active, not barred, has a profile, and neither of them blocked the other.</summary>
    public static async Task<bool> AllowedAsync(SwoovrDbContext db, Guid recipient, Guid actor, DateTimeOffset now, CancellationToken cancellationToken) =>
        await ActiveAsync(db, actor, cancellationToken) && !await BarredAsync(db, actor, now, cancellationToken)
        && await db.MemberProfiles.AnyAsync(p => p.AccountId == actor, cancellationToken)
        && !await db.Blocks.AnyAsync(b => (b.BlockerAccountId == recipient && b.BlockedAccountId == actor) || (b.BlockerAccountId == actor && b.BlockedAccountId == recipient), cancellationToken);

    /// <summary>
    /// Trip-start reminders (#49): once per trip, the day before it starts (or on the day, if it was added late) in the
    /// destination's time zone, to the traveller only. Returns how many were written.
    /// </summary>
    public async Task<int> TravelRemindersAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var db = Db;
        // Provider requests have a bounded HTTP timeout. Stale durable intents are uncertain, never resend candidates.
        var stale = now - TimeSpan.FromMinutes(5);
        await db.NotificationDeliveries.Where(d => d.Channel == "push" && d.Status == "attempting" && d.At < stale)
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.Status, "unknown").SetProperty(d => d.NextAttemptAt, (DateTimeOffset?)null), cancellationToken);
        // Closure outbox items contain ids only. Serialize dispatch per item; never duplicate the centre entry.
        var pendingClosures = await db.Notifications.AsNoTracking().Where(n => n.Kind == NotificationKind.ConversationEnded
                && !db.NotificationDeliveries.Any(d => d.NotificationId == n.Id && d.Channel == "dispatch" && d.Status == "complete"))
            .OrderBy(n => n.CreatedAt).Select(n => n.Id).Take(100).ToListAsync(cancellationToken);
        foreach (var id in pendingClosures) await DispatchClosureAsync(id, now, cancellationToken);
        var retries = await db.NotificationDeliveries.AsNoTracking().Where(d => d.Channel == "push" && d.Status == "retry" && d.Attempts < 3 && d.NextAttemptAt <= now)
            .Select(d => d.NotificationId).Distinct().Take(100).ToListAsync(cancellationToken);
        foreach (var id in retries) await DispatchClosureAsync(id, now, cancellationToken, retry: true);
        var earliest = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-1);
        var latest = earliest.AddDays(3);
        var trips = await (from t in db.Trips join c in db.GeoCities on t.GeoNameId equals c.GeoNameId
                           where t.CancelledAt == null && t.ArrivedAt == null && t.Arrival >= earliest && t.Arrival <= latest
                           select new { t.Id, t.AccountId, t.Arrival, c.TimeZone }).ToListAsync(cancellationToken);
        var sent = 0;
        foreach (var trip in trips)
        {
            var zone = NotificationPolicy.Zone(trip.TimeZone);
            var today = DateOnly.FromDateTime(zone is null ? now.UtcDateTime : TimeZoneInfo.ConvertTime(now, zone).DateTime);
            if (trip.Arrival != today && trip.Arrival != today.AddDays(1)) continue;
            var key = $"trip-start:{trip.Id}";
            if (await db.Notifications.AnyAsync(n => n.AccountId == trip.AccountId && n.DedupeKey == key, cancellationToken)) continue;
            await NotifyAsync(trip.AccountId, NotificationKind.Travel, null, null, trip.Id, now, cancellationToken, dedupe: key);
            if (await db.Notifications.AnyAsync(n => n.AccountId == trip.AccountId && n.DedupeKey == key, cancellationToken)) sent++;
        }
        return sent;
    }

    /// <summary>
    /// Issue 835 (D542): private profile review reminders. One per stale update, to an active member who isn't barred, whose
    /// last meaningful update (or, never updated since D542, the end of their profile steps) is at least the reminder age old,
    /// who has a mode on and visible, and whose "Profile review reminders" switch is on. Push and email follow their switches
    /// and quiet hours (NotificationPolicy). The dedupe key carries the update it is about, so the sweep is idempotent and a
    /// new update starts over. Nothing here touches Explore or ranking. Returns how many were written.
    /// </summary>
    public async Task<int> ProfileRemindersAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var db = Db;
        var days = Profiles.ProfileEndpoints.ReminderDays(services.GetRequiredService<IConfiguration>());
        if (days <= 0) return 0;
        var cutoff = now.AddDays(-days);
        var due = await Due(db, now, cutoff).OrderBy(p => p.AccountId).Select(p => p.AccountId).Take(500).ToListAsync(cancellationToken);
        var sent = 0;
        foreach (var account in due)
            if (await RemindAsync(account, now, days, cancellationToken)) sent++;
        return sent;
    }

    /// <summary>The members a reminder is due for (D542), as of the database now.</summary>
    private static IQueryable<MemberProfile> Due(SwoovrDbContext db, DateTimeOffset now, DateTimeOffset cutoff) =>
        from p in db.MemberProfiles.AsNoTracking()
        join a in db.Accounts on p.AccountId equals a.Id
        where a.Status == AccountStatus.Active && !p.Bot && p.OnboardingCompletedAt != null
            && (p.PublicContentUpdatedAt ?? p.OnboardingCompletedAt) <= cutoff
            && db.MemberModes.Any(m => m.AccountId == p.AccountId && m.Enabled && m.Visible)
            && !db.NotificationSettings.Any(s => s.AccountId == p.AccountId && !s.ProfileReminders)
            // PR 912 review: a suspended or terminated member gets no reminder (BarredAsync), so leave them out before the
            // batch limit, or they would fill every batch and starve everyone else.
            && !db.Sanctions.Any(s => s.AccountId == p.AccountId && s.LiftedAt == null && s.StartsAt <= now && (s.EndsAt == null || s.EndsAt > now)
                && (s.Kind == SanctionKind.Suspension || s.Kind == SanctionKind.Termination))
            // Already reminded about this update: skipped here so the batch always reaches the rest.
            && !db.Notifications.Any(n => n.AccountId == p.AccountId && n.Kind == NotificationKind.ProfileReminder
                && n.CreatedAt >= (p.PublicContentUpdatedAt ?? p.OnboardingCompletedAt))
            // Issue 831 (D545): at most one re-engagement reminder in any 14 days; an inactivity reminder goes first.
            && !db.Notifications.Any(n => n.AccountId == p.AccountId && n.Kind == NotificationKind.InactivityReminder && n.CreatedAt > now - InactivityPolicy.Spacing)
        select p;

    /// <summary>
    /// PR 912 review round 6 (D542): one member's reminder, revalidated from the database at its turn, not from the batch.
    /// Under a lock on their profile row (the row a freshness stamp updates), it rechecks the update basis, the switch, the
    /// standing and the visible mode, and writes the reminder in that transaction: a stamp committed first means no
    /// reminder; one committed after finds the reminder and settles it. The sends follow, and DeliverAsync rechecks the
    /// basis right before them. Returns whether a reminder was written.
    /// </summary>
    public async Task<bool> RemindAsync(Guid account, DateTimeOffset now, int days, CancellationToken cancellationToken)
    {
        var db = Db;
        Notification reminder;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM member_profiles WHERE account_id = {account} FOR UPDATE", cancellationToken);
            if (await Due(db, now, now.AddDays(-days)).Where(p => p.AccountId == account).SingleOrDefaultAsync(cancellationToken) is not { } profile
                || ProfileFreshness.ReminderBasis(profile, now, days) is not { } basis) return false;
            var key = ProfileFreshness.Dedupe(basis);
            if (await db.Notifications.AnyAsync(n => n.AccountId == account && n.DedupeKey == key, cancellationToken)) return false;
            reminder = new Notification { Id = Guid.NewGuid(), AccountId = account, Kind = NotificationKind.ProfileReminder, CreatedAt = now, UpdatedAt = now, DedupeKey = key };
            db.Notifications.Add(reminder);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
        try { await DeliverAsync(account, NotificationKind.ProfileReminder, null, null, null, now, null, reminder.DedupeKey, cancellationToken, reminder); }
        catch (Exception error) when (error is DbUpdateException or InvalidOperationException or HttpRequestException or IOException)
        {
            db.ChangeTracker.Clear();
            log.LogWarning("Notification {Kind} for {Account} not delivered: {Error}.", NotificationKind.ProfileReminder, account, error.GetType().Name);
        }
        return true;
    }

    /// <summary>
    /// Issue 831 (D545): private reminders while a member is away. Only while <c>Notifications:Inactivity:Enabled</c> is on (the
    /// Privacy Notice gate, Q228). To an active member who isn't barred, isn't an official bot, finished their profile steps,
    /// still shows in at least one mode (on, visible and not paused: otherwise there is nothing to pause) and hasn't turned
    /// "Reminders while I'm away" off, once they haven't used Swoovr for 30, 60, 90 or 180 whole UTC days. Only the highest
    /// threshold due is written, once per absence (the dedupe key carries the day the absence began), so the sweep is
    /// idempotent and new activity starts over. Never during the member's quiet hours (it waits for the next sweep after them),
    /// and never within 14 days of another re-engagement reminder (this or a profile review reminder). It only offers the
    /// pause: nothing here pauses, hides or removes anyone, or touches Explore. Returns how many were written.
    /// </summary>
    public async Task<int> InactivityRemindersAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!services.GetRequiredService<IConfiguration>().GetValue<bool>(InactivityPolicy.Switch)) return 0;
        var db = Db;
        var spaced = now - InactivityPolicy.Spacing;
        DateTimeOffset DayStart(int daysAgo) => new(InactivityPolicy.Day(now).AddDays(-daysAgo).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        // One query per threshold band (last seen between this threshold and the next, in whole UTC days), each leaving out
        // members already reminded at that threshold since they were last seen, so settled members never fill a batch.
        // PR 918 review: each band is walked in keyset pages (last seen, then id), so members held back below (quiet hours,
        // a switch turned off or a return since the query) can't keep everyone after them waiting. At most 500 are written.
        const int limit = 500;
        var sent = 0;
        var thresholds = InactivityPolicy.Thresholds;
        for (var i = thresholds.Count - 1; i >= 0 && sent < limit; i--)
        {
            var threshold = thresholds[i];
            var newest = DayStart(threshold - 1);
            DateTimeOffset? oldest = i + 1 < thresholds.Count ? DayStart(thresholds[i + 1] - 1) : null;
            var suffix = ":" + threshold.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var candidates = from p in db.MemberProfiles.AsNoTracking()
                             join a in db.Accounts on p.AccountId equals a.Id
                             where a.Status == AccountStatus.Active && !p.Bot && p.OnboardingCompletedAt != null
                                 && a.LastSeenAt < newest && (oldest == null || a.LastSeenAt >= oldest)
                                 && db.MemberModes.Any(m => m.AccountId == p.AccountId && m.Enabled && m.Visible && m.PausedAt == null)
                                 && !db.NotificationSettings.Any(s => s.AccountId == p.AccountId && !s.InactivityReminders)
                                 && !db.Sanctions.Any(s => s.AccountId == p.AccountId && s.LiftedAt == null && s.StartsAt <= now && (s.EndsAt == null || s.EndsAt > now)
                                     && (s.Kind == SanctionKind.Suspension || s.Kind == SanctionKind.Termination))
                                 && !db.Notifications.Any(n => n.AccountId == p.AccountId && n.Kind == NotificationKind.InactivityReminder
                                     && n.CreatedAt > a.LastSeenAt && n.DedupeKey != null && n.DedupeKey.EndsWith(suffix))
                                 && !db.Notifications.Any(n => n.AccountId == p.AccountId && n.CreatedAt > spaced
                                     && (n.Kind == NotificationKind.InactivityReminder || n.Kind == NotificationKind.ProfileReminder))
                             select new { p.AccountId, a.LastSeenAt };
            (DateTimeOffset At, Guid Id)? cursor = null;
            while (sent < limit)
            {
                var page = candidates;
                if (cursor is { } c) page = page.Where(m => m.LastSeenAt > c.At || m.LastSeenAt == c.At && m.AccountId.CompareTo(c.Id) > 0);
                var due = await page.OrderBy(m => m.LastSeenAt).ThenBy(m => m.AccountId).Take(limit).ToListAsync(cancellationToken);
                if (due.Count == 0) break;
                cursor = (due[^1].LastSeenAt, due[^1].AccountId);
                foreach (var member in due)
                {
                    if (sent >= limit) break;
                    if (await RemindIfStillAwayAsync(member.AccountId, member.LastSeenAt)) sent++;
                }
            }
        }
        return sent;

        async Task<bool> RemindIfStillAwayAsync(Guid accountId, DateTimeOffset lastSeenAt)
        {
            if (InactivityPolicy.Due(lastSeenAt, now) is not { } threshold) return false;
            var key = InactivityPolicy.Dedupe(lastSeenAt, threshold);
            if (await db.Notifications.AnyAsync(n => n.AccountId == accountId && n.DedupeKey == key, cancellationToken)) return false;
            // Race-safe: the switch is read again here (it may have changed since the query). Quiet hours: wait rather than
            // land silently; a later sweep sends it once they end.
            var settings = await SettingsAsync(db, accountId, cancellationToken);
            if (!settings.InactivityReminders || NotificationPolicy.InQuietHours(settings, now)) return false;
            // Race-safe: and the absence, just before writing (the member may have come back since the query).
            if (await db.Accounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => (DateTimeOffset?)a.LastSeenAt).SingleOrDefaultAsync(cancellationToken) != lastSeenAt) return false;
            await NotifyAsync(accountId, NotificationKind.InactivityReminder, null, null, null, now, cancellationToken, dedupe: key);
            return await db.Notifications.AnyAsync(n => n.AccountId == accountId && n.DedupeKey == key, cancellationToken);
        }
    }

    /// <summary>
    /// Issue 944 (D562, B053): tells founders 7 days and 1 day before their free Plus ends. A founder from before D562 has no
    /// stored end: their 7-day notice stores it, at least seven days ahead, so nobody loses Plus unannounced. Skipped while
    /// another grant would keep them on Plus past the end. Waits for quiet hours to end. The dedupe key keeps the sweep
    /// idempotent; the end is stored before the notice, so a failed notice is written by the next sweep. At most 1,000
    /// founders exist (D130), so they are read in one go. Returns how many were written.
    /// </summary>
    public async Task<int> FoundingPlusNoticesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var db = Db;
        var week = now.AddDays(7);
        var founders = await db.MemberProfiles.AsNoTracking()
            .Where(p => p.FoundingMember && !p.Bot && (p.FoundingPlusEndsAt == null || p.FoundingPlusEndsAt > now && p.FoundingPlusEndsAt <= week)
                && db.Accounts.Any(a => a.Id == p.AccountId && a.Status == AccountStatus.Active)).ToListAsync(cancellationToken);
        var sent = 0;
        foreach (var founder in founders)
        {
            if (FoundingPlus.Due(founder, now) is not { } due) continue;
            var (id, key) = (founder.AccountId, FoundingPlus.Dedupe(due.Days));
            if (await db.Notifications.AnyAsync(n => n.AccountId == id && n.DedupeKey == key, cancellationToken)) continue;
            var grants = await db.Entitlements.AsNoTracking().Where(e => e.AccountId == id && e.RevokedAt == null).ToListAsync(cancellationToken);
            if (EntitlementPolicy.Effective(grants, false, due.EndsAt) >= PlanTier.Plus) continue;
            if (NotificationPolicy.InQuietHours(await SettingsAsync(db, id, cancellationToken), now)) continue;
            // The place first: it outlives a deleted account, so a restore keeps the end announced here.
            if (founder.FoundingPlusEndsAt is null)
                await db.FounderPlaces.Where(p => p.Place == founder.FounderPlace).ExecuteUpdateAsync(u => u.SetProperty(p => p.PlusEndsAt, due.EndsAt), cancellationToken);
            if (founder.FoundingPlusEndsAt is null && await db.MemberProfiles.Where(p => p.AccountId == id && p.FoundingMember && p.FoundingPlusEndsAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.FoundingPlusEndsAt, due.EndsAt), cancellationToken) == 0) continue;
            await NotifyAsync(id, NotificationKind.FoundingPlusEnding, null, null, null, now, cancellationToken, dedupe: key);
            if (await db.Notifications.AnyAsync(n => n.AccountId == id && n.DedupeKey == key, cancellationToken)) sent++;
        }
        return sent;
    }

    /// <summary>
    /// Issue 839 (D543): the private "How did it go?" question after an accepted meet-up, once per member per meet-up, three hours
    /// after its planned end (MeetupFeedbackPolicy) and for 14 days after that. Only while <c>Meetups:Feedback:Enabled</c> is on;
    /// never to a member whose "After a meet-up" switch is off, who already answered, whose chat they no longer list, or whose
    /// session started from the meet-up is still running (or ended in a help request or a missed check-in). Only an accepted
    /// meet-up is asked about here: one called off by a block or disconnect after it happened still waits on My meet-ups.
    /// No actor or mode, so the item never names the other member; push follows the switches and quiet hours, and nothing
    /// is emailed. The dedupe key (the meet-up) keeps the sweep idempotent. Returns how many were written.
    /// </summary>
    public async Task<int> MeetupFeedbackAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!Connections.MeetupFeedbackEndpoints.Enabled(services.GetRequiredService<IConfiguration>())) return 0;
        var db = Db;
        var earliest = now - MeetupFeedbackPolicy.Window - MeetupFeedbackPolicy.Delay - TimeSpan.FromMinutes(MeetupPolicy.Durations.Max());
        var latest = now - MeetupFeedbackPolicy.Delay;
        // Skipped here when both members are settled (asked, answered, switched off or a bot). PR 914 review: the window is
        // walked in keyset pages, so rows skipped below for other reasons (a hidden chat, a barred member, a session holding
        // the question back) can't hold newer meet-ups out of the batch.
        var candidates = db.Meetups.AsNoTracking()
            .Where(m => m.AcceptedAt != null && (m.Status == MeetupStatus.Accepted || m.Status == MeetupStatus.Cancelled && m.AnsweredAt >= m.StartsAt)
                && m.StartsAt >= earliest && m.StartsAt <= latest
                && (!db.Notifications.Any(n => n.AccountId == m.ProposerAccountId && n.Kind == NotificationKind.MeetupFeedback && n.SubjectId == m.Id)
                        && !db.MeetupFeedback.Any(f => f.AccountId == m.ProposerAccountId && f.MeetupId == m.Id)
                        && !db.NotificationSettings.Any(s => s.AccountId == m.ProposerAccountId && !s.MeetupFeedback)
                        && !db.MemberProfiles.Any(p => p.AccountId == m.ProposerAccountId && p.Bot)
                    || !db.Notifications.Any(n => n.AccountId == m.RecipientAccountId && n.Kind == NotificationKind.MeetupFeedback && n.SubjectId == m.Id)
                        && !db.MeetupFeedback.Any(f => f.AccountId == m.RecipientAccountId && f.MeetupId == m.Id)
                        && !db.NotificationSettings.Any(s => s.AccountId == m.RecipientAccountId && !s.MeetupFeedback)
                        && !db.MemberProfiles.Any(p => p.AccountId == m.RecipientAccountId && p.Bot)));
        var sent = 0;
        (DateTimeOffset At, Guid Id)? cursor = null;
        while (true)
        {
            var page = candidates;
            if (cursor is { } c) page = page.Where(m => m.StartsAt > c.At || m.StartsAt == c.At && m.Id.CompareTo(c.Id) > 0);
            var due = await page.OrderBy(m => m.StartsAt).ThenBy(m => m.Id).Take(500).ToListAsync(cancellationToken);
            if (due.Count == 0) break;
            cursor = (due[^1].StartsAt, due[^1].Id);
            foreach (var meetup in due.Where(m => MeetupFeedbackPolicy.Open(m, now)))
                foreach (var member in new[] { meetup.ProposerAccountId, meetup.RecipientAccountId })
                {
                    var key = MeetupFeedbackPolicy.Dedupe(meetup.Id);
                    if (await db.Notifications.AnyAsync(n => n.AccountId == member && n.DedupeKey == key, cancellationToken)) continue;
                    if (await db.NotificationSettings.AnyAsync(s => s.AccountId == member && !s.MeetupFeedback, cancellationToken)) continue;
                    if (await db.MemberProfiles.AnyAsync(p => p.AccountId == member && p.Bot, cancellationToken)) continue;
                    if (!(await Connections.MeetupFeedbackEndpoints.OpenForAsync(db, member, [meetup.Id], now, enabled: true, cancellationToken)).Contains(meetup.Id)) continue;
                    await NotifyAsync(member, NotificationKind.MeetupFeedback, null, null, meetup.Id, now, cancellationToken, dedupe: key);
                    if (await db.Notifications.AnyAsync(n => n.AccountId == member && n.DedupeKey == key, cancellationToken)) sent++;
                }
            if (due.Count < 500) break;
        }
        return sent;
    }
}

/// <summary>Recovers pending closure notifications and writes travel reminders every 15 minutes (the `notifications sweep` command does the same once).</summary>
public sealed class NotificationWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<NotificationWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<Notifier>().TravelRemindersAsync(clock.GetUtcNow(), stoppingToken);
                // Issue 944 (D562): notices before free founding Plus ends.
                await scope.ServiceProvider.GetRequiredService<Notifier>().FoundingPlusNoticesAsync(clock.GetUtcNow(), stoppingToken);
                // Issue 831 (D545): inactivity reminders, before profile review reminders so they take the 14-day slot first.
                await scope.ServiceProvider.GetRequiredService<Notifier>().InactivityRemindersAsync(clock.GetUtcNow(), stoppingToken);
                // Issue 835 (D542): profile review reminders, in the same sweep.
                await scope.ServiceProvider.GetRequiredService<Notifier>().ProfileRemindersAsync(clock.GetUtcNow(), stoppingToken);
                // Issue 839 (D543): the private post-meet-up question, in the same sweep.
                await scope.ServiceProvider.GetRequiredService<Notifier>().MeetupFeedbackAsync(clock.GetUtcNow(), stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(exception, "Notification sweep failed.");
            }
            await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken);
        }
    }
}
