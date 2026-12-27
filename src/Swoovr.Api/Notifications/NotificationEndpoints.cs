using System.Globalization;
using Swoovr.Infrastructure.Messaging;
using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Connections;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Notifications;

/// <summary>Where a notification opens, and the trip's place for a travel reminder.</summary>
public static class NotificationLinks
{
    public static async Task<string> ForAsync(SwoovrDbContext db, Notification n, CancellationToken cancellationToken) => n.Kind switch
    {
        NotificationKind.Message or NotificationKind.ConversationEnded => $"/chats/{n.SubjectId}",
        NotificationKind.ReportOutcome => "/me/notices",
        NotificationKind.ReportReceived => ReportReceivedNotice.Link,
        // Issue 558: opens the decided photo with its reason (and Appeal where allowed) on Your photos. Only the id goes in the link.
        NotificationKind.PhotoDecision when n.SubjectId is { } decision => $"/me/photos?decision={decision:N}",
        NotificationKind.PhotoDecision => "/me/photos",
        // D454 (#530): the verification page shows the outcome (and the reason for a refusal).
        NotificationKind.PhotoVerified => "/me/verification",
        // Issue 818 (D539): the member's own links, with each one's status and member-safe reason.
        NotificationKind.SocialLinkDecision => "/me/profile#social-links",
        // Issue 835 (D542): the member's own profile editor.
        NotificationKind.ProfileReminder => "/me/profile",
        // Issue 831 (D545): the member's own profile, where each mode's card offers Pause (D535).
        NotificationKind.InactivityReminder => "/me/profile",
        // D562 (issue 944): the member's plan and its end.
        NotificationKind.FoundingPlusEnding => "/account/membership",
        // Issue 839 (D543): My meet-ups opens the question for that meet-up.
        NotificationKind.MeetupFeedback => n.SubjectId is { } meetup ? $"/me/meetups?feedback={meetup}" : "/me/meetups",
        NotificationKind.Support => SupportNotice.Ticket(n.SubjectId) is { } ticket ? $"/me/support/{ticket}" : "/me/support",
        NotificationKind.Request => "/connections",
        NotificationKind.Connection when n.ActorAccountId is { } actor
            && await db.MemberProfiles.Where(p => p.AccountId == actor).Select(p => (Guid?)p.PublicId).SingleOrDefaultAsync(cancellationToken) is { } person
            => $"/people/{person}?mode={n.ModeId}",
        NotificationKind.Connection => "/connections",
        NotificationKind.Travel => "/travel",
        NotificationKind.MeetingSafety => "/me/meeting-safety",
        NotificationKind.PolicyChange => await PolicyLinkAsync(db,n.SubjectId,cancellationToken),
        // Issue 588 (D446): the announcement's own page, reachable only from here.
        NotificationKind.Announcement when n.SubjectId is { } announcement => $"/me/notifications/announcements/{announcement}",
        _ => "/me/notices",
    };

    private static async Task<string> PolicyLinkAsync(SwoovrDbContext db,Guid? publication,CancellationToken token)
    {
        var path=await db.Set<PolicyNoticePublication>().Where(p=>p.Id==publication&&p.PublishedAt!=null).Select(p=>p.Link).SingleOrDefaultAsync(token);
        return PolicyNoticePolicy.AllowedLink(path)?path!:"/safety";
    }

    public static Task<string?> PlaceAsync(SwoovrDbContext db, Guid trip, CancellationToken cancellationToken) =>
        (from t in db.Trips join c in db.GeoCities on t.GeoNameId equals c.GeoNameId where t.Id == trip select c.Name).SingleOrDefaultAsync(cancellationToken);
}

/// <summary>
/// The member's notification centre and settings (#49; policy §10). The centre is worded when read: an item from someone
/// now blocked (either way), suspended, terminated or deleted disappears, and a barred member sees account
/// notices and own-report updates only. Settings: kinds, push, email, private previews, quiet hours, muted modes and photos in chat. Push devices
/// use configured APNs/FCM or explicitly labelled Development simulation (D210).
/// </summary>
public static class NotificationEndpoints
{
    public static void Map(WebApplication app)
    {
        var me = app.MapGroup("/api/me").RequireAuthorization();

        me.MapGet("/notifications", async (ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken, ageGateExempt: true, barredExempt: true);
            if (denied is not null) return denied;
            return Results.Ok(await CentreAsync(accounts.Db!, current!.Account!.Id, current.Enforcement.Barred, clock.GetUtcNow(), cancellationToken,
                meetupFeedback: Connections.MeetupFeedbackEndpoints.Enabled(configuration)));
        });
        me.MapPost("/notifications/{id:guid}/read", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken, ageGateExempt: true, barredExempt: true);
            if (denied is not null) return denied;
            var item = await accounts.Db!.Notifications.SingleOrDefaultAsync(n => n.Id == id && n.AccountId == current!.Account!.Id, cancellationToken);
            if (item is null) return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That notification isn't available.");
            item.ReadAt ??= clock.GetUtcNow();
            await accounts.Db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });
        me.MapPost("/notifications/read", async (ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken, ageGateExempt: true, barredExempt: true);
            if (denied is not null) return denied;
            var now = clock.GetUtcNow();
            await accounts.Db!.Notifications.Where(n => n.AccountId == current!.Account!.Id && n.ReadAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(n => n.ReadAt, now), cancellationToken);
            return Results.NoContent();
        });

        me.MapGet("/notification-settings", async (ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            return denied ?? Results.Ok(await SettingsViewAsync(accounts.Db!, current!.Account!.Id, cancellationToken, configuration));
        });
        me.MapPut("/notification-settings", async (NotificationSettingsUpdate update, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            IHubContext<MessagesHub> hub, IConfiguration configuration, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (db, account, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
            var from = Time(update.QuietFrom);
            var until = Time(update.QuietUntil);
            // D554: stored as IANA; a Windows id kept from before D554 is saved as its IANA zone (PR 924 review).
            var zone = NotificationPolicy.IanaId(update.TimeZone ?? NotificationPolicy.DefaultTimeZone) ?? update.TimeZone ?? NotificationPolicy.DefaultTimeZone;
            var modes = await db.ConnectionModes.Select(m => m.Id).ToListAsync(cancellationToken);
            var muted = update.MutedModes ?? [];
            var channels = update.ModeChannels;
            if (from.Invalid || until.Invalid || from.Value is null != until.Value is null || NotificationPolicy.Zone(zone) is null
                || muted.Distinct().Count() != muted.Count || muted.Any(m => !modes.Contains(m))
                || channels is not null && (channels.Any(c => c is null || !modes.Contains(c.Mode)) || channels.Select(c => c.Mode).Distinct().Count() != channels.Count))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidSettings, "Check the quiet hours (both times, as HH:mm), the time zone and the modes.");
            // #300 (D380): 0 is Off, otherwise 3, 5 or 10; omitted keeps the current choice.
            if (!MessagingPolicy.TryChooseUnansweredLimit(null, update.UnansweredLimit, out _))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidSettings, "Choose Off, 3, 5 or 10 unanswered messages.");
            var settings = await db.NotificationSettings.SingleOrDefaultAsync(s => s.AccountId == account, cancellationToken);
            if (settings is null) db.NotificationSettings.Add(settings = new NotificationSettings { AccountId = account });
            settings.Messages = update.Messages ?? true;
            settings.Requests = update.Requests ?? true;
            settings.Connections = update.Connections ?? true;
            settings.Travel = update.Travel ?? true;
            settings.ProfileReminders = update.ProfileReminders ?? settings.ProfileReminders; // D542: omitted keeps the current choice
            settings.MeetupFeedback = update.MeetupFeedback ?? settings.MeetupFeedback; // D543: omitted keeps the current choice
            settings.InactivityReminders = update.InactivityReminders ?? settings.InactivityReminders; // D545: omitted keeps the current choice
            settings.Push = update.Push ?? true;
            settings.Email = update.Email ?? true;
            settings.PrivatePreviews = update.PrivatePreviews ?? true;
            settings.ChatPhotos = update.ChatPhotos ?? settings.ChatPhotos; // D390: omitted keeps the current choice
            var limitBefore = settings.UnansweredLimit;
            MessagingPolicy.TryChooseUnansweredLimit(settings.UnansweredLimit, update.UnansweredLimit, out var limit);
            settings.UnansweredLimit = limit;
            (settings.QuietFrom, settings.QuietUntil, settings.TimeZone, settings.UpdatedAt) = (from.Value, until.Value, zone, now);
            settings.ZoneFollowsDevice = update.ZoneFollowsDevice ?? settings.ZoneFollowsDevice; // D554: omitted keeps the choice
            // D554: per-mode channels. Sent: they replace everything. Not sent (an older client): MutedModes mutes the listed modes,
            // unmutes fully muted ones it leaves out, and keeps a mode with only one channel off.
            var before = await db.NotificationModeMutes.Where(m => m.AccountId == account).ToListAsync(cancellationToken);
            var rows = channels is not null
                ? channels.Where(c => !c.Push || !c.Email).Select(c => new NotificationModeMute { AccountId = account, ModeId = c.Mode, Push = c.Push, Email = c.Email })
                : muted.Select(m => new NotificationModeMute { AccountId = account, ModeId = m })
                    .Concat(before.Where(b => (b.Push || b.Email) && !muted.Contains(b.ModeId)).Select(b => new NotificationModeMute { AccountId = account, ModeId = b.ModeId, Push = b.Push, Email = b.Email }));
            var next = rows.ToList();
            db.NotificationModeMutes.RemoveRange(before);
            await db.SaveChangesAsync(cancellationToken);
            db.NotificationModeMutes.AddRange(next);
            Audit.Record(db, now, account, "account", "notifications.settings", "account", account.ToString());
            await db.SaveChangesAsync(cancellationToken);
            // #300 (D380): a looser limit takes effect at once in chats already open on the other members' screens.
            await MessagingEndpoints.PushReleasedAsync(hub, await MessagingEndpoints.ReleasedByAsync(db, account, limitBefore, limit, cancellationToken), cancellationToken);
            return Results.Ok(await SettingsViewAsync(db, account, cancellationToken, configuration));
        });

        // Issue 841 (D554): a signed-in device says which IANA zone it is in. The latest report wins whichever device sent it;
        // quiet hours use it while the member follows the device. No location is sent or kept, only the zone id.
        me.MapPut("/device-time-zone", async (DeviceTimeZoneReport report, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            if (NotificationPolicy.Zone(report.TimeZone) is null)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidSettings, "Send an IANA time zone such as Australia/Adelaide.");
            var (db, account, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
            var settings = await db.NotificationSettings.SingleOrDefaultAsync(s => s.AccountId == account, cancellationToken);
            if (settings is null) db.NotificationSettings.Add(settings = new NotificationSettings { AccountId = account, UpdatedAt = now });
            // The same zone within a day needs no write (every page load reports it).
            var reported = NotificationPolicy.IanaId(report.TimeZone)!;
            if (settings.DeviceTimeZone == reported && settings.DeviceTimeZoneAt > now - TimeSpan.FromDays(1)) return Results.NoContent();
            (settings.DeviceTimeZone, settings.DeviceTimeZoneAt) = (reported, now);
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        // #415 (D390): the chat settings on their own, so saving them never touches (or restores) any other notification setting.
        me.MapPut("/chat-settings", async (ChatSettingsUpdate update, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            IHubContext<MessagesHub> hub, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            if (!MessagingPolicy.TryChooseUnansweredLimit(null, update.UnansweredLimit, out _))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidSettings, "Choose Off, 3, 5 or 10 unanswered messages.");
            var (db, account, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
            var settings = await db.NotificationSettings.SingleOrDefaultAsync(s => s.AccountId == account, cancellationToken);
            if (settings is null) db.NotificationSettings.Add(settings = new NotificationSettings { AccountId = account });
            settings.ChatPhotos = update.ChatPhotos ?? settings.ChatPhotos;
            var limitBefore = settings.UnansweredLimit;
            MessagingPolicy.TryChooseUnansweredLimit(settings.UnansweredLimit, update.UnansweredLimit, out var limit);
            (settings.UnansweredLimit, settings.UpdatedAt) = (limit, now);
            Audit.Record(db, now, account, "account", "notifications.chat-settings", "account", account.ToString());
            await db.SaveChangesAsync(cancellationToken);
            await MessagingEndpoints.PushReleasedAsync(hub, await MessagingEndpoints.ReleasedByAsync(db, account, limitBefore, limit, cancellationToken), cancellationToken);
            return Results.Ok(await SettingsViewAsync(db, account, cancellationToken));
        });

        me.MapGet("/devices", async (ClaimsPrincipal user, AccountResolver accounts, IPushSender push, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            return Results.Ok(await accounts.Db!.PushDevices.Where(d => d.AccountId == current!.Account!.Id && d.InvalidatedAt == null).OrderBy(d => d.CreatedAt)
                .Select(d => new PushDeviceView(d.Id, d.Platform, d.CreatedAt, push.Kind == "simulated")).ToListAsync(cancellationToken));
        });
        me.MapPost("/devices", async (PushDeviceRegistration registration, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            PushKeys keys, IPushSender push, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (db, account, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
            if (!NotificationPolicy.ValidPlatform(registration.Platform) || !NotificationPolicy.ValidToken(registration.Token) || registration.InstallationId == Guid.Empty)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidDevice, "That device can't be registered.");
            if (keys.Protector is not { } protector) return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.NotConfigured, "Push token storage isn't configured.");
            if (push.Kind == "providers" && registration.Token!.StartsWith("simulated-", StringComparison.Ordinal))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidDevice, "A real provider token is required.");
            await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, account, cancellationToken);
            if (!await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == account && a.Status == AccountStatus.Active, cancellationToken)) return Results.Forbid();
            var hash = protector.Hash(registration.Platform!, registration.Token!);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // Serialize capacity/rotation per account as well as token ownership and installation identity.
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({0x50555348}, hashtext({account.ToString()}))", cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({hash}))", cancellationToken);
            if (registration.InstallationId is { } installation)
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({installation.ToString()}))", cancellationToken);
            var device = registration.InstallationId is { } install
                ? await db.PushDevices.SingleOrDefaultAsync(d => d.InstallationId == install, cancellationToken) : null;
            if (device is not null && device.AccountId != account && device.Token != hash)
                return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That installation isn't available.");
            // Possession of the same provider token transfers it off the previous account. Never return their id.
            await db.PushDevices.Where(d => d.Token == hash && d.AccountId != account).ExecuteDeleteAsync(cancellationToken);
            if (device?.AccountId != account) device = null;
            device ??= await db.PushDevices.SingleOrDefaultAsync(d => d.AccountId == account && d.Token == hash, cancellationToken);
            var created = device is null;
            if (created || device!.InvalidatedAt is not null)
            {
                if (await db.PushDevices.CountAsync(d => d.AccountId == account && d.InvalidatedAt == null, cancellationToken) >= NotificationPolicy.DevicesMax)
                    return Problem(StatusCodes.Status409Conflict, ProblemCodes.DeviceLimit, $"You can receive notifications on up to {NotificationPolicy.DevicesMax} devices.");
            }
            if (created) db.PushDevices.Add(device = new PushDevice { Id = Guid.NewGuid(), AccountId = account, CreatedAt = now });
            if (device is not null)
                await db.PushDevices.Where(d => d.AccountId == account && d.Token == hash && d.Id != device.Id).ExecuteDeleteAsync(cancellationToken);
            // Rotation keeps the owned device id, preferences and delivery provenance, replacing the encrypted token.
            device!.Platform = registration.Platform!; device.Token = hash; device.InstallationId = registration.InstallationId ?? device.InstallationId;
            device.TokenCipher = protector.Protect(device.Id, account, device.Platform, registration.Token!);
            device.TokenKeyVersion = protector.CurrentVersion; device.LastSeenAt = now; device.InvalidatedAt = null;
            Audit.Record(db, now, account, "account", created ? "device.registered" : "device.rotated", "push-device", device.Id.ToString(), device.Platform);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            var view = new PushDeviceView(device.Id, device.Platform, device.CreatedAt, push.Kind == "simulated");
            return created ? Results.Created($"/api/me/devices/{device.Id}", view) : Results.Ok(view);
        });
        me.MapDelete("/devices/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            // Open even while barred, so a member can always stop notifications reaching a device.
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken, ageGateExempt: true, barredExempt: true);
            if (denied is not null) return denied;
            var account = current!.Account!.Id;
            var deleted = await accounts.Db!.PushDevices.Where(d => d.Id == id && d.AccountId == account).ExecuteDeleteAsync(cancellationToken);
            if (deleted == 0) return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That device isn't registered.");
            Audit.Record(accounts.Db, clock.GetUtcNow(), account, "account", "device.removed", "push-device", id.ToString());
            await accounts.Db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });
    }

    private static (TimeOnly? Value, bool Invalid) Time(string? text) =>
        string.IsNullOrEmpty(text) ? (null, false)
        : TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? (time, false) : (null, true);

    /// <remarks>Issue 831 (D545): InactivityRemindersOffered says whether this host sends inactivity reminders at all (the Privacy Notice gate).</remarks>
    public static async Task<NotificationSettingsView> SettingsViewAsync(SwoovrDbContext db, Guid account, CancellationToken cancellationToken, IConfiguration? configuration = null)
    {
        var s = await Notifier.SettingsAsync(db, account, cancellationToken);
        var off = await db.NotificationModeMutes.Where(m => m.AccountId == account).ToDictionaryAsync(m => m.ModeId, cancellationToken);
        var muted = off.Values.Where(m => !m.Push && !m.Email).Select(m => m.ModeId).Order(StringComparer.Ordinal).ToList();
        // D554: every mode with its own push and email switch (a mode without a row has both on).
        var channels = (await db.ConnectionModes.OrderBy(m => m.Id).Select(m => m.Id).ToListAsync(cancellationToken))
            .Select(m => off.TryGetValue(m, out var row) ? new ModeChannelsView(m, row.Push, row.Email) : new ModeChannelsView(m, true, true)).ToList();
        var devices = await db.PushDevices.CountAsync(d => d.AccountId == account && d.InvalidatedAt == null, cancellationToken);
        return new(s.Messages, s.Requests, s.Connections, s.Travel, s.Push, s.Email, s.PrivatePreviews, s.QuietFrom?.ToString("HH:mm", CultureInfo.InvariantCulture),
            s.QuietUntil?.ToString("HH:mm", CultureInfo.InvariantCulture), s.TimeZone, muted, s.ChatPhotos, devices, s.UnansweredLimit ?? 0,
            s.ProfileReminders, s.MeetupFeedback, s.InactivityReminders, configuration?.GetValue<bool>(InactivityPolicy.Switch) == true,
            channels, s.ZoneFollowsDevice, s.DeviceTimeZone, NotificationPolicy.EffectiveZone(s).Id);
    }

    /// <summary>The centre as the member may see it now: worded here, from ids, with the rules applied again.</summary>
    /// <param name="meetupFeedback">Whether <c>Meetups:Feedback:Enabled</c> is on (D543). Off (the default), no "How did it go?"
    /// item shows, whatever was written while it was on (PR 914 review round 3).</param>
    public static async Task<NotificationCentre> CentreAsync(SwoovrDbContext db, Guid me, bool barred, DateTimeOffset now, CancellationToken cancellationToken, bool meetupFeedback = false)
    {
        if(!await db.Accounts.AnyAsync(a=>a.Id==me&&a.Status==AccountStatus.Active,cancellationToken))return new([],0);
        var rows = await db.Notifications.Where(n => n.AccountId == me && (!barred || n.Kind == NotificationKind.Account || n.Kind==NotificationKind.ReportOutcome || n.Kind==NotificationKind.ReportReceived || n.Kind==NotificationKind.Support || n.Kind == NotificationKind.PhotoDecision || n.Kind == NotificationKind.FoundingPlusEnding))
            .OrderByDescending(n => n.UpdatedAt).Take(NotificationPolicy.PageSize * 2).ToListAsync(cancellationToken);
        var outcomeIds=rows.Where(n=>n.Kind==NotificationKind.ReportOutcome&&n.SubjectId!=null).Select(n=>n.SubjectId!.Value).ToList();
        var ownOutcomes=await db.Reports.Where(r=>r.ReporterAccountId==me&&outcomeIds.Contains(r.Id)).Select(r=>r.Id).ToListAsync(cancellationToken);
        // D487 (issue 719): a "received" item shows only for the member's own report, with that report's support reference.
        var receivedIds=rows.Where(n=>n.Kind==NotificationKind.ReportReceived&&n.SubjectId!=null).Select(n=>n.SubjectId!.Value).ToList();
        var ownReceived=await db.Reports.Where(r=>r.ReporterAccountId==me&&receivedIds.Contains(r.Id)).ToDictionaryAsync(r=>r.Id,r=>r.SupportReference,cancellationToken);
        var actors = rows.Where(n => n.ActorAccountId is not null).Select(n => n.ActorAccountId!.Value).Distinct().ToList();
        var allowed = new Dictionary<Guid, bool>();
        foreach (var actor in actors) allowed[actor] = await Notifier.AllowedAsync(db, me, actor, now, cancellationToken);
        var teamAllowed = new Dictionary<Guid, bool>();
        foreach (var chat in rows.Where(n => n.Kind == NotificationKind.Message && n.ActorAccountId is null && n.SubjectId is not null).Select(n => n.SubjectId!.Value).Distinct())
            teamAllowed[chat] = await Notifier.TeamReplyParticipantAsync(db, me, NotificationKind.Message, chat, cancellationToken) is { } other
                && await Notifier.AllowedAsync(db, me, other, now, cancellationToken);
        var names = await db.MemberProfiles.Where(p => actors.Contains(p.AccountId)).ToDictionaryAsync(p => p.AccountId, p => p.DisplayName ?? "Someone", cancellationToken);
        var aliases = await db.MemberModes.Where(m => actors.Contains(m.AccountId)).ToListAsync(cancellationToken);
        var conversationIds = rows.Where(n => n.Kind == NotificationKind.Message && n.SubjectId != null).Select(n => n.SubjectId!.Value).ToList();
        var origins = await db.Conversations.Where(c => conversationIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.OriginModeId, cancellationToken);
        var labels = await db.ConnectionModes.ToDictionaryAsync(m => m.Id, m => m.Label, cancellationToken);
        var tripIds = rows.Where(n => n.Kind == NotificationKind.Travel && n.SubjectId is not null).Select(n => n.SubjectId!.Value).ToList();
        var trips = await (from t in db.Trips join c in db.GeoCities on t.GeoNameId equals c.GeoNameId
                           where tripIds.Contains(t.Id) && t.CancelledAt == null select new { t.Id, t.Arrival, c.Name, c.TimeZone }).ToDictionaryAsync(t => t.Id, cancellationToken);
        var publicationIds=rows.Where(n=>n.Kind==NotificationKind.PolicyChange&&n.SubjectId!=null).Select(n=>n.SubjectId!.Value).ToList();
        var publications=await db.Set<PolicyNoticePublication>().AsNoTracking().Where(p=>publicationIds.Contains(p.Id)).ToDictionaryAsync(p=>p.Id,cancellationToken);
        var ownPublicationIds=await db.Set<PolicyNoticeRecipient>().Where(r=>r.AccountId==me&&r.Status=="centre-recorded"&&publicationIds.Contains(r.PublicationId)).Select(r=>r.PublicationId).ToListAsync(cancellationToken);
        // Issue 835 (D542): a review reminder the member has since acted on (a meaningful update after it) no longer shows.
        // D562: the end is read now, so the notice always gives the current date; none once founding membership is removed.
        var foundingEnds = rows.Any(n => n.Kind == NotificationKind.FoundingPlusEnding)
            ? await db.MemberProfiles.Where(p => p.AccountId == me && p.FoundingMember).Select(p => p.FoundingPlusEndsAt).SingleOrDefaultAsync(cancellationToken) : null;
        var updatedAt = rows.Any(n => n.Kind == NotificationKind.ProfileReminder)
            ? await db.MemberProfiles.Where(p => p.AccountId == me).Select(p => p.PublicContentUpdatedAt).SingleOrDefaultAsync(cancellationToken) : null;
        // Issue 839 (D543): the "How did it go?" item shows only while that question is still open for the member.
        var feedbackMeetups = rows.Where(n => n.Kind == NotificationKind.MeetupFeedback && n.SubjectId != null).Select(n => n.SubjectId!.Value).ToList();
        var openFeedback = feedbackMeetups.Count == 0 ? [] : await Connections.MeetupFeedbackEndpoints.OpenForAsync(db, me, feedbackMeetups, now, meetupFeedback, cancellationToken);
        var broadcastIds = rows.Where(n => n.Kind == NotificationKind.Announcement && n.SubjectId != null).Select(n => n.SubjectId!.Value).ToList();
        var broadcasts = await db.Broadcasts.AsNoTracking().Where(b => broadcastIds.Contains(b.Id) && b.WithdrawnAt == null).ToDictionaryAsync(b => b.Id, b => b.Title, cancellationToken);
        var items = new List<NotificationView>();
        foreach (var n in rows)
        {
            if (n.Kind == NotificationKind.Announcement && (n.SubjectId is not { } broadcast || !broadcasts.ContainsKey(broadcast))) continue;
            if(n.Kind==NotificationKind.ReportOutcome&&(n.SubjectId is not{}source||!ownOutcomes.Contains(source)||n.ActorAccountId!=null||n.ModeId!=null))continue;
            if(n.Kind==NotificationKind.ReportReceived&&(n.SubjectId is not{}received||!ownReceived.ContainsKey(received)||n.ActorAccountId!=null||n.ModeId!=null))continue;
            if(n.Kind==NotificationKind.PolicyChange&&(n.ActorAccountId!=null||n.ModeId!=null||n.SubjectId is not{}publicationId
                ||!ownPublicationIds.Contains(publicationId)||!publications.TryGetValue(publicationId,out var publication)
                ||!PolicyNoticePolicy.CanDisplay(publication,now)||n.DedupeKey!=PolicyNoticePolicy.Dedupe(publicationId)))continue;
            if (n.ActorAccountId is { } actor && !allowed[actor]) continue;
            if (n.Kind == NotificationKind.ProfileReminder && ProfileFreshness.Handled(n.CreatedAt, updatedAt, n.DedupeKey)) continue;
            if (n.Kind == NotificationKind.MeetupFeedback && (n.SubjectId is not { } asked || !openFeedback.Contains(asked) || n.ActorAccountId != null)) continue;
            // PR 785/787 review: a Swoovr team reply (no actor) shows only while the chat's other participant may still reach the member.
            if (n.Kind == NotificationKind.Message && n.ActorAccountId is null && (n.SubjectId is not { } teamChat || !teamAllowed.GetValueOrDefault(teamChat))) continue;
            var name = n.ActorAccountId is { } who && names.TryGetValue(who, out var known) ? known
                // D510 (PR 787 review): a message with no sender is a Swoovr team reply in a bot chat.
                : n.Kind == NotificationKind.Message && n.ActorAccountId is null ? BotHandoffPolicy.TeamName : "Someone";
            var nameMode = n.ModeId ?? (n.Kind == NotificationKind.Message && n.SubjectId is { } conversationId ? origins.GetValueOrDefault(conversationId) : null);
            if (n.ActorAccountId is { } named) name = ModePrivacy.DisplayName(aliases.FirstOrDefault(m => m.AccountId == named && m.ModeId == nameMode)?.DisplayName, name)!;
            var mode = n.ModeId is { } id && labels.TryGetValue(id, out var label) ? label : null;
            string? title = n.Kind switch
            {
                NotificationKind.PolicyChange => "Safety policy update: "+publications[n.SubjectId!.Value].Title,
                NotificationKind.Announcement => "From Swoovr: " + broadcasts[n.SubjectId!.Value],
                NotificationKind.PhotoDecision => "There is an update to one of your photos. Open Your photos to review it.",
                // D546 (issue 836): a reverification notice has its own line, chosen by its key (ids only).
                NotificationKind.PhotoVerified => Swoovr.Api.Verification.PhotoReverificationEndpoints.NotificationTitle(n.DedupeKey)
                    ?? "There is an update to your Photo Verified request. Open Verification to see it.",
                NotificationKind.SocialLinkDecision => "There is an update to one of your social links. Open your profile to see it.",
                NotificationKind.ProfileReminder => ProfileFreshness.ReminderLine,
                NotificationKind.MeetupFeedback => MeetupFeedbackPolicy.PromptLine,
                NotificationKind.InactivityReminder => InactivityPolicy.ReminderLine,
                NotificationKind.FoundingPlusEnding => foundingEnds is { } foundingEnd ? FoundingPlus.Title(foundingEnd, now) : null,
                NotificationKind.Support => "Swoovr support replied to your request. Open Support to read it.",
                NotificationKind.ReportOutcome => "There is an update to a report you submitted. Open Notices and reports to review it.",
                NotificationKind.ReportReceived => ReportReceivedNotice.Title(ownReceived[n.SubjectId!.Value]),
                NotificationKind.ConversationEnded => ConversationEnding.Notification,
                NotificationKind.MeetingSafety => "You have a meeting safety update. Open it to check in.",
                NotificationKind.Message => n.Count > 1 ? $"{n.Count} new messages from {name}" : $"New message from {name}",
                NotificationKind.Request => mode is null ? $"{name} sent you a request" : $"{name} sent you a {mode} request",
                NotificationKind.Connection => mode is null ? $"{name} accepted your request" : $"{name} accepted your {mode} request",
                NotificationKind.Travel when n.SubjectId is { } trip && trips.TryGetValue(trip, out var t) => $"Your trip to {t.Name} starts {When(t.Arrival, t.TimeZone, now)}",
                NotificationKind.Travel => null,
                _ => "There's a notice about your account",
            };
            if (title is null) continue;
            items.Add(new(n.Id, Wire(n.Kind), title, await NotificationLinks.ForAsync(db, n, cancellationToken), n.Count, n.UpdatedAt, n.ReadAt is not null));
            if (items.Count == NotificationPolicy.PageSize) break;
        }
        return new(items, items.Count(i => !i.Read), barred ? 0 : await RequestEndpoints.PendingReceivedAsync(db, me, cancellationToken),
            barred ? 0 : await MessagingEndpoints.UnreadTotalAsync(db, me, cancellationToken));
    }

    private static string When(DateOnly arrival, string zone, DateTimeOffset now)
    {
        var local = NotificationPolicy.Zone(zone) is { } tz ? TimeZoneInfo.ConvertTime(now, tz).DateTime : now.UtcDateTime;
        var today = DateOnly.FromDateTime(local);
        return arrival == today ? "today" : arrival == today.AddDays(1) ? "tomorrow" : "on " + arrival.ToString("d MMMM", CultureInfo.InvariantCulture);
    }
}
