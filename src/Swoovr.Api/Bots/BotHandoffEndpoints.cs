using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Api.Connections;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;
using static Swoovr.Api.Accounts.AdminEndpoints;

namespace Swoovr.Api.Bots;

/// <summary>
/// D510 (#768): Admin → Bot conversations, for Support and Admin (Trust &amp; Safety counts as Support; CONFIRMED, owner
/// 1 December 2026).
///
/// Access:
/// - Staff see a handed-off question only, never the chat. D527 (#860): and the request's thread after it (the member's follow-ups,
///   while <c>Bots:Handoff:Conversation:Enabled</c> is on, and the team's replies), read with the question under the same rules.
/// - The list carries no question text. Reading one handoff is logged as sensitive access (<see cref="StaffAccessPolicy.Classify"/>).
/// - Staff with a conflict of interest never see a handoff about that member or bot.
/// - Changes need a recent sign-in and the revision the caller saw (409 on a race).
/// - Audits hold ids and machine values only.
///
/// Actions:
/// - Claim: an unassigned item, or any item for an Admin.
/// - Release: the assignee or an Admin, for a claimed item only; it goes back to the queue unassigned (D527).
/// - Reply: the assignee or an Admin, and only while the chat is open. It writes a "staffReply" message in the bot chat,
///   shown as "Swoovr team" (never as the bot), delivered and notified like any message, and can resolve the item at once.
/// - Resolve or cancel: closes the item.
///
/// A handoff whose chat closed (block, disconnect, deletion) is cancelled when the queue is read. No reply time is promised.
/// </summary>
public static class BotHandoffEndpoints
{
    public const int ListLimit = 200;

    public static void Map(WebApplication app)
    {
        var admin = app.MapGroup("/api/admin").RequireAuthorization();
        admin.MapGet("/bot-handoffs", ListAsync);
        admin.MapGet("/bot-handoffs/{id:guid}", ReadAsync);
        admin.MapGet("/bot-handoffs/{id:guid}/stamp", StampAsync);
        admin.MapPost("/bot-handoffs/{id:guid}/claim", (Guid id, BotHandoffAction request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
            ChangeAsync(id, request.ExpectedRevision, user, accounts, clock, token, Act(false), (h, staff, admin, now) =>
            {
                if (h.AssigneeId is not null && h.AssigneeId != staff && !admin) return Problem(StatusCodes.Status409Conflict, BotHandoffCodes.NotAssignee, "Someone else is already looking at this.");
                (h.Status, h.AssigneeId, h.ClaimedAt) = (BotHandoffStatus.Assigned, staff, now);
                return null;
            }, "bot.handoff-claimed"));
        admin.MapPost("/bot-handoffs/{id:guid}/release", (Guid id, BotHandoffAction request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
            ChangeAsync(id, request.ExpectedRevision, user, accounts, clock, token, BotHandoffPolicy.CanRelease, (h, _, _, _) =>
            {
                // D527 (#860): back to the queue, unassigned, for another staff member to pick up; the thread stays with it.
                (h.Status, h.AssigneeId, h.ClaimedAt) = (BotHandoffStatus.Pending, null, null);
                return null;
            }, "bot.handoff-released"));
        admin.MapPost("/bot-handoffs/{id:guid}/resolve", (Guid id, BotHandoffAction request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
            ChangeAsync(id, request.ExpectedRevision, user, accounts, clock, token, Act(true), (h, _, _, now) =>
            {
                (h.Status, h.ClosedAt) = (BotHandoffStatus.Resolved, now);
                return null;
            }, "bot.handoff-resolved"));
        admin.MapPost("/bot-handoffs/{id:guid}/cancel", (Guid id, BotHandoffAction request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
            ChangeAsync(id, request.ExpectedRevision, user, accounts, clock, token, Act(false), (h, _, _, now) =>
            {
                (h.Status, h.ClosedAt, h.CancelReason) = (BotHandoffStatus.Cancelled, now, BotHandoffPolicy.CancelStaff);
                return null;
            }, "bot.handoff-cancelled"));
        admin.MapPost("/bot-handoffs/{id:guid}/reply", ReplyAsync);
        admin.MapGet("/bot-handoffs/{id:guid}/links", LinksAsync);
        admin.MapPost("/bot-handoffs/{id:guid}/photos/{mediaId:guid}/view", PhotoViewAsync);
    }

    /// <summary>
    /// D556 (#893, Q224.1 A): a short-lived staff link to a member's photo in this request's thread. Support or Admin, a recent
    /// sign-in and MFA (MfaPrivilegedMiddleware), and the conflict exclusion, as reading the request. Only a photo the thread names,
    /// once screening passed or flagged it; a blocked one is withheld (its case and hold are on the sender) and never opens. Each
    /// view is recorded (media review views and the audit) and is a sensitive change in the staff access log.
    /// </summary>
    private static async Task<IResult> PhotoViewAsync(Guid id, Guid mediaId, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await GateAsync(user, accounts, clock, token);
        if (denied is not null) return denied;
        var (db, me, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
        var handoff = await db.BotHandoffs.AsNoTracking().SingleOrDefaultAsync(h => h.Id == id, token);
        if (handoff is null || await StaffAccessEndpoints.ExcludedAsync(db, me, [handoff.MemberAccountId, handoff.BotAccountId], token)) return NotFound();
        await using var barrier = await Retention.PreservationLease.SharedAsync(db, token);
        var item = await db.MediaItems.SingleOrDefaultAsync(i => i.Id == mediaId && i.Purpose == HandoffPhotoPolicy.Purpose && i.AccountId == handoff.MemberAccountId
            && db.BotHandoffMessages.Any(m => m.HandoffId == id && m.MediaId == mediaId && !m.FromTeam), token);
        if (item is null || !HandoffPhotoPolicy.Openable(item))
            return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownPhoto, "That photo can't be opened.");
        if (accounts.Services.GetRequiredService<Media.MediaLinks>().For(item.Id, "handoff", now) is not { } link)
            return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.MediaUnavailable, "Photo links aren't configured.");
        db.MediaReviewViews.Add(new MediaReviewView { MediaId = item.Id, ActorAccountId = me, Purpose = $"bot-handoff {id:N}", At = now });
        Audit.Record(db, now, me, "account", "media.viewed", "media", item.Id.ToString(), "bot-handoff");
        await db.SaveChangesAsync(token);
        return Results.Ok(new MediaReviewLink(item.Id, link, now + MediaPolicy.LinkLifetime));
    }

    /// <summary>D555 (#893): how many of the member's own support cases Admin offers as quick links (newest first).</summary>
    public const int CaseLinkLimit = 10;

    /// <summary>
    /// D555 (#893, Q224.3 A): the quick links staff may add to a reply here: the fixed Swoovr pages, then the member's own support
    /// cases (requests the member opened, or staff opened for them, through Swoovr; newest first). Keys and case numbers only,
    /// never titles or text, with the same staff, sign-in and conflict rules as reading the request.
    /// </summary>
    private static async Task<IResult> LinksAsync(Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await GateAsync(user, accounts, clock, token);
        if (denied is not null) return denied;
        var (db, me) = (accounts.Db!, current!.Account!.Id);
        var handoff = await db.BotHandoffs.AsNoTracking().SingleOrDefaultAsync(h => h.Id == id, token);
        if (handoff is null || await StaffAccessEndpoints.ExcludedAsync(db, me, [handoff.MemberAccountId, handoff.BotAccountId], token)) return NotFound();
        var cases = await MemberCasesAsync(db, handoff.MemberAccountId, CaseLinkLimit, token);
        return Results.Ok(new BotHandoffLinks([.. StaffQuickLinks.Fixed, .. cases.Select(StaffQuickLinks.Case)]));
    }

    /// <summary>
    /// D555: the member's own support cases (newest first). PR 925 review: from the durable helpdesk ledger (one row per ticket,
    /// with its customer; the member's customer from their ticketing identity), not yet disposed, plus any Swoovr recorded
    /// creating that the ledger hasn't seen yet. The integration's operation markers alone are purged after 90 days (D333),
    /// while a request can stay open, or kept for 24 months once closed.
    /// </summary>
    public static async Task<List<long>> MemberCasesAsync(SwoovrDbContext db, Guid member, int limit, CancellationToken token)
    {
        var ledger = await Ledger(db, member).Select(r => new { Id = r.ProviderTicketId, At = r.FirstSeenAt }).ToListAsync(token);
        var created = await Created(db, member).GroupBy(o => o.ProviderTicketId!.Value).Select(g => new { Id = g.Key, At = g.Max(o => o.CreatedAt) }).ToListAsync(token);
        return ledger.Concat(created).GroupBy(c => c.Id).Select(g => (Id: g.Key, At: g.Min(c => c.At)))
            .OrderByDescending(c => c.At).ThenByDescending(c => c.Id).Take(limit).Select(c => c.Id).ToList();
    }

    /// <summary>D555: every chosen link is a fixed page or one of the member's own support cases.</summary>
    public static async Task<bool> LinksAllowedAsync(SwoovrDbContext db, Guid member, IReadOnlyList<string> keys, CancellationToken token)
    {
        var cases = keys.Select(StaffQuickLinks.CaseId).Where(c => c is not null).Select(c => c!.Value).Distinct().ToList();
        if (cases.Count == 0) return true;
        var owned = (await Ledger(db, member).Where(r => cases.Contains(r.ProviderTicketId)).Select(r => r.ProviderTicketId).ToListAsync(token))
            .Concat(await Created(db, member).Where(o => cases.Contains(o.ProviderTicketId!.Value)).Select(o => o.ProviderTicketId!.Value).ToListAsync(token))
            .ToHashSet();
        return cases.All(owned.Contains);
    }

    private static IQueryable<HelpdeskTicketRetention> Ledger(SwoovrDbContext db, Guid member) =>
        db.Set<HelpdeskTicketRetention>().AsNoTracking().Where(r => r.State != HelpdeskRetentionState.Disposing && r.State != HelpdeskRetentionState.Disposed
            && db.Set<TicketingIdentity>().Any(i => i.AccountId == member && i.ProviderUserId != null && i.ProviderUserId == r.ProviderCustomerId));

    private static IQueryable<TicketingOperation> Created(SwoovrDbContext db, Guid member) =>
        db.Set<TicketingOperation>().AsNoTracking()
            .Where(o => o.AccountId == member && o.Kind == "create-ticket" && o.State == TicketingOperationState.Applied && o.ProviderTicketId != null);

    private static async Task<IResult> ListAsync(string? status, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await StaffAsync(user, accounts, AccountRole.Support, token);
        if (denied is not null) return denied;
        var (db, me) = (accounts.Db!, current!.Account!.Id);
        await CancelClosedAsync(db, clock.GetUtcNow(), token);
        var excluded = StaffAccessEndpoints.ExcludedSubjects(db, me);
        var rows = db.BotHandoffs.AsNoTracking().Where(h => !excluded.Contains(h.MemberAccountId) && !excluded.Contains(h.BotAccountId));
        rows = status switch
        {
            "resolved" => rows.Where(h => h.Status == BotHandoffStatus.Resolved),
            "cancelled" => rows.Where(h => h.Status == BotHandoffStatus.Cancelled),
            "all" => rows,
            _ => rows.Where(h => h.Status == BotHandoffStatus.Pending || h.Status == BotHandoffStatus.Assigned),
        };
        var page = await (status is "resolved" or "cancelled" or "all" ? rows.OrderByDescending(h => h.CreatedAt) : rows.OrderBy(h => h.CreatedAt)).Take(ListLimit).ToListAsync(token);
        return Results.Ok(await SummariesAsync(db, page, me, token));
    }

    /// <summary>
    /// Issue 813: the handoffs waiting for someone to claim them ("Waiting" in Bot conversations) that this staff member may see,
    /// for the navigation count and the overview. Same rules as the queue: closed chats are cancelled first, and the
    /// conflict-of-interest exclusion applies. A count only; no question text leaves here.
    /// </summary>
    public static async Task<int> WaitingAsync(SwoovrDbContext db, Guid staff, DateTimeOffset now, CancellationToken token)
    {
        await CancelClosedAsync(db, now, token);
        var excluded = StaffAccessEndpoints.ExcludedSubjects(db, staff);
        return await db.BotHandoffs.CountAsync(h => h.Status == BotHandoffStatus.Pending && !excluded.Contains(h.MemberAccountId) && !excluded.Contains(h.BotAccountId), token);
    }

    private static Func<BotHandoff?, long, Guid, bool, BotHandoffRefusal> Act(bool needsAssignee) =>
        (handoff, expected, staff, admin) => BotHandoffPolicy.CanAct(handoff, expected, staff, admin, needsAssignee);

    private static async Task<IResult> ReadAsync(Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, IConfiguration configuration, CancellationToken token)
    {
        // PR 787 review (P1): reading a question needs the same recent sign-in as changing it (D510).
        var (current, denied) = await GateAsync(user, accounts, clock, token);
        if (denied is not null) return denied;
        var (db, me) = (accounts.Db!, current!.Account!.Id);
        await CancelClosedAsync(db, clock.GetUtcNow(), token);
        var handoff = await db.BotHandoffs.AsNoTracking().SingleOrDefaultAsync(h => h.Id == id, token);
        if (handoff is null || await StaffAccessEndpoints.ExcludedAsync(db, me, [handoff.MemberAccountId, handoff.BotAccountId], token)) return NotFound();
        var summary = (await SummariesAsync(db, [handoff], me, token))[0];
        // D527 (#860): the rest of the request, in order, read with the question (one sensitive view of the whole thread).
        var thread = await db.BotHandoffMessages.AsNoTracking().Where(m => m.HandoffId == handoff.Id).OrderBy(m => m.SentAt).ThenBy(m => m.Id)
            .Select(m => new { m.Id, m.FromTeam, m.Text, m.SentAt, m.Links, m.MediaId }).ToListAsync(token);
        // D556 (#893): a photo line carries its id and state only; the image opens through the photo view.
        var photoIds = thread.Where(m => m.MediaId is not null).Select(m => m.MediaId!.Value).ToList();
        var photos = photoIds.Count == 0 ? [] : await db.MediaItems.AsNoTracking().Where(i => photoIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, token);
        var items = thread.Select(m => new BotHandoffThreadItem(m.Id, m.FromTeam, m.Text, m.SentAt, StaffQuickLinks.Read(m.Links) is { Count: > 0 } keys ? keys : null,
            m.MediaId, m.MediaId is { } photo ? HandoffPhotoPolicy.StaffState(photos.GetValueOrDefault(photo)) : null)).ToList();
        return Results.Ok(new BotHandoffDetail(summary, handoff.Question, handoff.QuestionErasedAt is not null, items, handoff.SharesFollowUps && StructuredFlowProvider.ConversationEnabled(configuration)));
    }

    /// <summary>
    /// D527 (#860): status, revision and how many messages the thread holds, so the open Admin page refreshes only when something
    /// changed. No text, so it isn't logged as a sensitive view (StaffAccessPolicy.Classify); the same staff and conflict rules.
    /// </summary>
    private static async Task<IResult> StampAsync(Guid id, ClaimsPrincipal user, AccountResolver accounts, CancellationToken token)
    {
        var (current, denied) = await StaffAsync(user, accounts, AccountRole.Support, token);
        if (denied is not null) return denied;
        var (db, me) = (accounts.Db!, current!.Account!.Id);
        var handoff = await db.BotHandoffs.AsNoTracking().SingleOrDefaultAsync(h => h.Id == id, token);
        if (handoff is null || await StaffAccessEndpoints.ExcludedAsync(db, me, [handoff.MemberAccountId, handoff.BotAccountId], token)) return NotFound();
        // PR 926 review: a photo's screening finishing changes neither the revision nor the count, so its state is in the stamp too.
        var photoIds = await db.BotHandoffMessages.AsNoTracking().Where(m => m.HandoffId == id && m.MediaId != null).OrderBy(m => m.SentAt).ThenBy(m => m.Id)
            .Select(m => m.MediaId!.Value).ToListAsync(token);
        var photos = photoIds.Count == 0 ? [] : await db.MediaItems.AsNoTracking().Where(i => photoIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, token);
        return Results.Ok(new BotHandoffStamp(Wire(handoff.Status), handoff.Revision, await db.BotHandoffMessages.CountAsync(m => m.HandoffId == id, token),
            BotHandoffStamp.PhotoStates(photoIds.Select(i => HandoffPhotoPolicy.StaffState(photos.GetValueOrDefault(i))))));
    }

    private static async Task<IResult> ChangeAsync(Guid id, long expected, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token,
        Func<BotHandoff?, long, Guid, bool, BotHandoffRefusal> can, Func<BotHandoff, Guid, bool, DateTimeOffset, IResult?> change, string action)
    {
        var (current, denied) = await GateAsync(user, accounts, clock, token);
        if (denied is not null) return denied;
        var (db, me, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
        var isAdmin = current.Allows(AccountRole.Admin);
        await CancelClosedAsync(db, now, token);
        var conversationId = await db.BotHandoffs.AsNoTracking().Where(h => h.Id == id).Select(h => (Guid?)h.ConversationId).SingleOrDefaultAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        // PR 785 review: the conversation row first, as ReplyAsync and the bot responder take it, so a staff change and a member's
        // cancellation (answered under that lock) are serialized and neither overwrites the other.
        if (conversationId is { } chat) await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM conversations WHERE id = {chat} FOR UPDATE", token);
        var handoff = await LockAsync(db, id, me, token);
        if (Refused(can(handoff, expected, me, isAdmin)) is { } refused) return refused;
        if (change(handoff!, me, isAdmin, now) is { } problem) return problem;
        var closedCard = !BotHandoffPolicy.Open(handoff!.Status) ? await ClearStateAsync(db, handoff, now, token) : null;
        handoff.Revision++;
        Audit.Record(db, now, me, "account", action, "bot-handoff", handoff.Id.ToString(), handoff.CancelReason);
        // D511: resolutions and staff cancellations are counted (never who did them).
        if (handoff.Status is BotHandoffStatus.Resolved or BotHandoffStatus.Cancelled)
            await BotInsightsRecorder.CountAsync(db, now, handoff.BotAccountId, handoff.ModeId, handoff.FlowVersionId,
                handoff.Status == BotHandoffStatus.Resolved ? BotMetrics.HandoffResolved : BotMetrics.HandoffCancelled, "handoff", token);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        await PushClosedCardAsync(accounts.Services, db, handoff.MemberAccountId, closedCard, now, token);
        return Results.Ok((await SummariesAsync(db, [handoff], me, token))[0]);
    }

    private static async Task<IResult> ReplyAsync(Guid id, BotHandoffReply request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await GateAsync(user, accounts, clock, token);
        if (denied is not null) return denied;
        if (MessagingPolicy.CleanText(request.Text) is not { } text) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidMessage, "Write 1 to 2,000 characters.");
        // D555 (#893): quick links from the fixed list only, at most three; never trimmed silently.
        var (links, invalidLinks) = StaffQuickLinks.Clean(request.Links);
        if (invalidLinks) return Problem(StatusCodes.Status400BadRequest, BotHandoffCodes.InvalidLinks, "Choose up to three links from the list.");
        var (db, me, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
        var isAdmin = current.Allows(AccountRole.Admin);
        await CancelClosedAsync(db, now, token);
        var peek = await db.BotHandoffs.AsNoTracking().SingleOrDefaultAsync(h => h.Id == id, token);
        if (peek is null) return NotFound();
        // The same order as a member's send: the member's lifecycle, the preservation barrier, then the conversation row.
        await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, peek.MemberAccountId, token);
        await using var barrier = await Retention.PreservationLease.SharedAsync(db, token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM conversations WHERE id = {peek.ConversationId} FOR UPDATE", token);
        var handoff = await LockAsync(db, id, me, token);
        if (Refused(BotHandoffPolicy.CanAct(handoff, request.ExpectedRevision, me, isAdmin, needsAssignee: true)) is { } refused) return refused;
        if (!await LinksAllowedAsync(db, handoff!.MemberAccountId, links, token))
            return Problem(StatusCodes.Status400BadRequest, BotHandoffCodes.InvalidLinks, "That support case isn't one of this member's.");
        var stored = StaffQuickLinks.Store(links);
        var conversation = await MessagingEndpoints.OpenAsync(db, handoff!.ConversationId, handoff.BotAccountId, token);
        // PR 785 review: the same standing rules as the bot's own replies (BotResponder): both accounts active, neither suspended,
        // terminated or restricted from messages.
        if (conversation is null || !await MessagingEndpoints.ParticipatesAsync(db, handoff.MemberAccountId, now, token)
            || !await MessagingEndpoints.ParticipatesAsync(db, handoff.BotAccountId, now, token))
            return Problem(StatusCodes.Status409Conflict, BotHandoffCodes.ChatClosed, "The chat is closed, so a reply can't be sent.");
        var latest = await db.Messages.Where(m => m.ConversationId == conversation.Id).MaxAsync(m => (DateTimeOffset?)m.SentAt, token) ?? now;
        // Sent in the bot chat, from the bot's side of it, but always shown as "Swoovr team"; who wrote it is in the audit only.
        var message = new Message { Id = Guid.NewGuid(), ConversationId = conversation.Id, SenderAccountId = handoff.BotAccountId, Kind = MessageKind.StaffReply, Body = text,
            SentAt = BotTurnPolicy.SentAt(now, latest, 0), Links = stored };
        db.Messages.Add(message);
        // D527 (#860): the reply joins the request's thread, so whoever holds it next sees the whole conversation.
        db.BotHandoffMessages.Add(new BotHandoffMessage { Id = Guid.NewGuid(), HandoffId = handoff.Id, MessageId = message.Id, FromTeam = true, Text = text, SentAt = message.SentAt, Links = stored });
        conversation.LastMessageAt = message.SentAt;
        handoff.RepliedAt = now;
        Guid? closedCard = null;
        if (request.Resolve)
        {
            (handoff.Status, handoff.ClosedAt) = (BotHandoffStatus.Resolved, now);
            closedCard = await ClearStateAsync(db, handoff, now, token);
        }
        handoff.Revision++;
        // D555: the audit names the link keys (machine values, never text).
        var detail = (request.Resolve, stored) switch
        {
            (true, null) => "resolved",
            (true, { } keys) => "resolved links=" + keys.Replace(' ', ','),
            (false, { } keys) => "links=" + keys.Replace(' ', ','),
            _ => null,
        };
        Audit.Record(db, now, me, "account", "bot.handoff-replied", "bot-handoff", handoff.Id.ToString(), detail);
        if (request.Resolve)
        {
            Audit.Record(db, now, me, "account", "bot.handoff-resolved", "bot-handoff", handoff.Id.ToString());
            await BotInsightsRecorder.CountAsync(db, now, handoff.BotAccountId, handoff.ModeId, handoff.FlowVersionId, BotMetrics.HandoffResolved, "handoff", token);
        }
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        await barrier.DisposeAsync();
        await lifecycle.DisposeAsync();
        await BetaMessageAudience.SendAsync(accounts.Services, handoff.MemberAccountId, MessagingEndpoints.View(message, handoff.MemberAccountId, now), token);
        await PushClosedCardAsync(accounts.Services, db, handoff.MemberAccountId, closedCard, now, token);
        // PR 787 review: no actor, so the notification and push say "Swoovr team", never the bot's name.
        await accounts.Services.GetRequiredService<Notifications.Notifier>().NotifyAsync(handoff.MemberAccountId, NotificationKind.Message, null, null,
            conversation.Id, now, token, text);
        return Results.Ok((await SummariesAsync(db, [handoff], me, token))[0]);
    }

    /// <summary>Support or Admin, with a recent sign-in (to read a question or change anything).</summary>
    private static async Task<(CurrentAccount? Current, IResult? Denied)> GateAsync(ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await StaffAsync(user, accounts, AccountRole.Support, token);
        if (denied is not null) return (null, denied);
        if (!current!.RecentlyAuthenticated(clock.GetUtcNow())) return (null, Problem(StatusCodes.Status403Forbidden, ProblemCodes.StaleSession, "Sign in again to do this."));
        return (current, null);
    }

    /// <summary>The handoff row, locked, unless a conflict of interest keeps this staff member away.</summary>
    private static async Task<BotHandoff?> LockAsync(SwoovrDbContext db, Guid id, Guid staff, CancellationToken token)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM bot_handoffs WHERE id = {id} FOR UPDATE", token);
        var handoff = await db.BotHandoffs.SingleOrDefaultAsync(h => h.Id == id, token);
        if (handoff is null || await StaffAccessEndpoints.ExcludedAsync(db, staff, [handoff.MemberAccountId, handoff.BotAccountId], token)) return null;
        return handoff;
    }

    private static IResult? Refused(BotHandoffRefusal refusal) => refusal switch
    {
        BotHandoffRefusal.None => null,
        BotHandoffRefusal.NotFound => NotFound(),
        BotHandoffRefusal.Closed => Problem(StatusCodes.Status409Conflict, BotHandoffCodes.Closed, "This conversation is already resolved or cancelled."),
        BotHandoffRefusal.NotAssignee => Problem(StatusCodes.Status409Conflict, BotHandoffCodes.NotAssignee, "Claim it first; someone else is looking at it."),
        BotHandoffRefusal.NotClaimed => Problem(StatusCodes.Status409Conflict, BotHandoffCodes.NotClaimed, "Nobody has claimed this, so there's nothing to release."),
        _ => Problem(StatusCodes.Status409Conflict, BotHandoffCodes.Changed, "Someone else changed this. Reload and try again."),
    };

    private static IResult NotFound() => Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That conversation isn't available.");

    /// <summary>
    /// The chat no longer points at a closed handoff, so the bot stops showing the waiting card. PR 785 review: the waiting card
    /// still open in the chat is closed too (superseded), so "Cancel my request" is no longer offered or accepted for a question
    /// staff already resolved or cancelled. Returns that card's message id, for <see cref="PushClosedCardAsync"/> after the commit.
    /// </summary>
    private static async Task<Guid?> ClearStateAsync(SwoovrDbContext db, BotHandoff handoff, DateTimeOffset now, CancellationToken token)
    {
        var state = await db.BotConversationStates.SingleOrDefaultAsync(s => s.ConversationId == handoff.ConversationId && s.HandoffId == handoff.Id, token);
        if (state is not null) state.HandoffId = null;
        var waiting = await db.BotCards.Where(c => c.ConversationId == handoff.ConversationId && c.NodeId == BotCopy.PendingNodeId && c.SupersededAt == null && c.ChosenAt == null)
            .ToListAsync(token);
        foreach (var card in waiting) card.SupersededAt = now;
        return waiting.OrderByDescending(c => c.CreatedAt).FirstOrDefault()?.MessageId;
    }

    /// <summary>After the commit: the member's open sessions show the closed waiting card in place (same message id).</summary>
    private static async Task PushClosedCardAsync(IServiceProvider services, SwoovrDbContext db, Guid member, Guid? cardMessage, DateTimeOffset now, CancellationToken token)
    {
        if (cardMessage is not { } id) return;
        // PR 787 review: never push back a card the member hid, or one from before they hid the chat (BotResponder.VisibleAsync).
        var conversation = await db.Messages.AsNoTracking().Where(m => m.Id == id).Select(m => (Guid?)m.ConversationId).SingleOrDefaultAsync(token);
        if (conversation is null) return;
        var message = (await BotResponder.VisibleAsync(db, member, conversation.Value, [id], token)).GetValueOrDefault(id);
        var card = await db.BotCards.AsNoTracking().SingleOrDefaultAsync(c => c.MessageId == id, token);
        if (message is not null && card is not null) await BetaMessageAudience.SendAsync(services, member, MessagingEndpoints.View(message, member, now, card: card), token);
    }

    /// <summary>
    /// D510: an open handoff whose chat closed (a block, a disconnect, a deleted account) can't be answered; it is cancelled
    /// ("closed"). Run whenever the queue is read or changed, so staff never work on one.
    /// </summary>
    public static async Task<int> CancelClosedAsync(SwoovrDbContext db, DateTimeOffset now, CancellationToken token)
    {
        var stale = await db.BotHandoffs.Where(h => (h.Status == BotHandoffStatus.Pending || h.Status == BotHandoffStatus.Assigned)
                && (db.Conversations.Any(c => c.Id == h.ConversationId && c.ClosedAt != null)
                    || db.Blocks.Any(b => b.BlockerAccountId == h.MemberAccountId && b.BlockedAccountId == h.BotAccountId || b.BlockerAccountId == h.BotAccountId && b.BlockedAccountId == h.MemberAccountId)
                    || !db.Accounts.Any(a => a.Id == h.MemberAccountId && a.Status == AccountStatus.Active)))
            .AsNoTracking().ToListAsync(token);
        if (stale.Count == 0) return 0;
        // PR 812 review: each cancellation and its count commit together, and only the reader whose update moved the row counts
        // it, so two queue reads at once never count one cancellation twice.
        var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        var cancelled = 0;
        try
        {
            foreach (var handoff in stale)
            {
                var moved = await db.BotHandoffs.Where(h => h.Id == handoff.Id && (h.Status == BotHandoffStatus.Pending || h.Status == BotHandoffStatus.Assigned))
                    .ExecuteUpdateAsync(u => u.SetProperty(h => h.Status, BotHandoffStatus.Cancelled).SetProperty(h => h.ClosedAt, now)
                        .SetProperty(h => h.CancelReason, BotHandoffPolicy.CancelClosed).SetProperty(h => h.Revision, h => h.Revision + 1), token);
                if (moved == 0) continue;
                cancelled++;
                (handoff.Status, handoff.ClosedAt, handoff.CancelReason) = (BotHandoffStatus.Cancelled, now, BotHandoffPolicy.CancelClosed);
                await ClearStateAsync(db, handoff, now, token); // the chat is closed or blocked: nothing to push
                Audit.Record(db, now, null, "system", "bot.handoff-cancelled", "bot-handoff", handoff.Id.ToString(), BotHandoffPolicy.CancelClosed);
                await BotInsightsRecorder.CountAsync(db, now, handoff.BotAccountId, handoff.ModeId, handoff.FlowVersionId, BotMetrics.HandoffCancelled, "handoff", token);
            }
            await db.SaveChangesAsync(token);
            if (own is not null) await own.CommitAsync(token);
        }
        finally { if (own is not null) await own.DisposeAsync(); }
        return cancelled;
    }

    private static async Task<List<BotHandoffSummary>> SummariesAsync(SwoovrDbContext db, IReadOnlyList<BotHandoff> page, Guid me, CancellationToken token)
    {
        var people = page.SelectMany(h => new[] { h.BotAccountId, h.MemberAccountId }).Distinct().ToList();
        var names = await db.MemberProfiles.AsNoTracking().Where(p => people.Contains(p.AccountId)).ToDictionaryAsync(p => p.AccountId, p => p.DisplayName, token);
        var staffIds = page.Where(h => h.AssigneeId is not null).Select(h => h.AssigneeId!.Value).Distinct().ToList();
        var staff = await db.Accounts.AsNoTracking().Where(a => staffIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.RegisteredFirstName is { Length: > 0 } first ? first + (a.RegisteredLastName is { Length: > 0 } last ? " " + last[..1] + "." : "") : "Staff", token);
        var conversations = page.Select(h => h.ConversationId).Distinct().ToList();
        var open = await db.Conversations.AsNoTracking().Where(c => conversations.Contains(c.Id) && c.ClosedAt == null).Select(c => c.Id).ToListAsync(token);
        return page.Select(h => new BotHandoffSummary(h.Id, Wire(h.Status), h.ModeId, h.BotAccountId, names.GetValueOrDefault(h.BotAccountId), h.MemberAccountId,
            names.GetValueOrDefault(h.MemberAccountId), h.Reason, h.CreatedAt, h.ClaimedAt, h.RepliedAt, h.ClosedAt, h.CancelReason, h.AssigneeId,
            h.AssigneeId is { } a ? staff.GetValueOrDefault(a) : null, h.AssigneeId == me, open.Contains(h.ConversationId), h.Revision)).ToList();
    }
}
