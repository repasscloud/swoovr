using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Moderation;

/// <summary>
/// Reports, moderation, appeals and notices (D131, D133–D135), plus the admin account tools the admin app needs: the
/// staff-to-member link (D134, D146), the home-city move override (D150) and Plus grants (D151). Members report and
/// appeal; staff work cases only through these admin routes, which the member BFF never forwards (D136). Audit entries
/// carry ids and machine values only, never report text, reasons, names or evidence.
/// </summary>
public static class ModerationEndpoints
{
    private static readonly JsonSerializerOptions SnapshotJson = new(JsonSerializerDefaults.Web);

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        // D190: `kind=serious` lists the Serious Safety Incident categories; otherwise the routine ones.
        // Q212 (D517): each category also says whether report images can be added, so the web shows the picker only then.
        api.MapGet("/report-categories", async (string? kind, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration, CancellationToken cancellationToken) =>
        {
            var (_, denied) = await MemberAsync(user, accounts, cancellationToken,policyExempt:true);
            var serious = kind == "serious";
            var attachments = ReportAttachmentEndpoints.Enabled(configuration);
            return denied ?? Results.Ok(await accounts.Db!.ReportCategories.Where(c => c.Available && c.Serious == serious).OrderBy(c => c.SortOrder)
                .Select(c => new ReportCategoryView(c.Id, c.Label, attachments, ReportPolicy.PhotoClaimCategories.Contains(c.Id))).ToListAsync(cancellationToken));
        });
        api.MapPost("/reports", ReportAsync);
        // D499 (#86): images a reporter uploads first, then names in the report.
        ReportAttachmentEndpoints.Map(api);
        api.MapGet("/me/reports", async (ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken, barredExempt:true);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            // D190: the general outcome once the case is closed: whether any action followed the report, never which.
            var mine = await (from r in db.Reports
                              join c in db.ModerationCases on r.CaseId equals c.Id
                              join k in db.ReportCategories on r.CategoryId equals k.Id
                              where r.ReporterAccountId == current!.Account!.Id
                              orderby r.CreatedAt descending
                              select new { r.Id, r.SubjectType, r.CategoryId, c.Status, r.CreatedAt, k.Serious,
                                  Action = db.Sanctions.Any(s => s.CaseId == c.Id && s.StartsAt >= r.CreatedAt)||db.Set<ContentRemoval>().Any(x=>x.CaseId==c.Id&&x.RemovedAt>=r.CreatedAt) }).Take(100).ToListAsync(cancellationToken);
            return Results.Ok(mine.Select(r => new MyReportView(r.Id, Wire(r.SubjectType), r.CategoryId, ReportPolicy.ReporterStatus(r.Status), r.CreatedAt,
                ReportPolicy.Outcome(r.Status, r.Action), r.Serious)).ToList());
        });
        // D190 (policy §9): everyone the member has dealt with, so a report stays possible after a block, a disconnect or
        // the other account's deletion. One row per person: their conversation if there is one, else the latest request.
        api.MapGet("/me/safety/people", async (ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken,policyExempt:true);
            if (denied is not null) return denied;
            var (db, me) = (accounts.Db!, current!.Account!.Id);
            var conversations = await db.Conversations.Where(c => c.PairLow == me || c.PairHigh == me).OrderByDescending(c => c.CreatedAt).Take(200).ToListAsync(cancellationToken);
            var requests = await db.ConnectionRequests.Where(r => r.FromAccountId == me || r.ToAccountId == me).OrderByDescending(r => r.CreatedAt).Take(200).ToListAsync(cancellationToken);
            var others = conversations.Select(c => c.PairLow == me ? c.PairHigh : c.PairLow).Concat(requests.Select(r => r.FromAccountId == me ? r.ToAccountId : r.FromAccountId)).Distinct().ToList();
            var names = await db.MemberProfiles.Where(p => others.Contains(p.AccountId)).ToDictionaryAsync(p => p.AccountId, p => p.DisplayName, cancellationToken);
            var blocked = (await db.Blocks.Where(b => b.BlockerAccountId == me && others.Contains(b.BlockedAccountId) || b.BlockedAccountId == me && others.Contains(b.BlockerAccountId))
                .Select(b => b.BlockerAccountId == me ? b.BlockedAccountId : b.BlockerAccountId).ToListAsync(cancellationToken)).ToHashSet();
            var people = new List<SafetyPerson>();
            foreach (var other in others)
            {
                var name = names.TryGetValue(other, out var n) ? n ?? "Someone" : "Deleted member";
                var deleted = !names.ContainsKey(other);
                if (conversations.FirstOrDefault(c => c.PairLow == other || c.PairHigh == other) is { } c)
                    people.Add(new("conversation", c.Id, name, deleted ? "deleted" : blocked.Contains(other) || c.ClosedReason == ClosedReasons.Blocked ? "blocked"
                        : c.ClosedReason == ClosedReasons.Disconnected ? "disconnected" : c.ClosedAt is null ? "connected" : "ended", c.CreatedAt,
                        Latest(c.CreatedAt, c.LastMessageAt, c.ClosedAt)));
                else if (requests.FirstOrDefault(r => r.FromAccountId == other || r.ToAccountId == other) is { } r)
                    people.Add(new("request", r.Id, name, blocked.Contains(other) ? "blocked" : r.Status switch
                    {
                        ConnectionRequestStatus.Accepted => "connected",
                        ConnectionRequestStatus.Pending => "pending",
                        ConnectionRequestStatus.Disconnected => "disconnected",
                        ConnectionRequestStatus.Declined => "declined",
                        _ => "ended",
                    }, r.CreatedAt, Latest(r.CreatedAt, r.AnsweredAt, r.EndedAt)));
            }
            // issue 217: newest interaction first, so the Privacy & safety page can show the latest three.
            return Results.Ok(people.OrderByDescending(p => p.LastInteractionAt ?? p.Since).ToList());
        });
        api.MapGet("/me/notices", async (ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken, ageGateExempt: true, barredExempt: true);
            if (denied is not null) return denied;
            return Results.Ok(await NoticesAsync(accounts.Db!, current!.Account!.Id, clock.GetUtcNow(), cancellationToken));
        });
        api.MapPost("/me/notices/{id:guid}/read", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken, ageGateExempt: true, barredExempt: true);
            if (denied is not null) return denied;
            var notice = await accounts.Db!.MemberNotices.SingleOrDefaultAsync(n => n.Id == id && n.AccountId == current!.Account!.Id, cancellationToken);
            if (notice is null) return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That notice isn't available.");
            notice.ReadAt ??= clock.GetUtcNow();
            await accounts.Db!.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });
        api.MapPost("/me/appeals", async (NewAppeal request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken, ageGateExempt: true, barredExempt: true);
            if (denied is not null) return denied;
            var (db, me, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
            await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, me, cancellationToken);
            await using var barrier = await Retention.PreservationLease.ExclusiveAsync(db, cancellationToken);
            if (!await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == me && a.Status == AccountStatus.Active, cancellationToken)) return Results.Forbid();
            if (request.Text is { Length: > ReportPolicy.TextMax }) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidReport, "Keep it under 2,000 characters.");
            var sanction = await db.Sanctions.FindAsync([request.SanctionId], cancellationToken);
            // Another member's sanction reads the same as none.
            if (sanction is null || sanction.AccountId != me) return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That action isn't available.");
            if (!ModerationPolicy.MayAppeal(sanction, me, await db.Appeals.AnyAsync(a => a.SanctionId == sanction.Id, cancellationToken), now))
                return Problem(StatusCodes.Status409Conflict, ProblemCodes.AppealNotAllowed, "This action can't be appealed.");
            var appeal = new Appeal { Id = Guid.NewGuid(), SanctionId = sanction.Id, AccountId = me, Text = Clean(request.Text), Status = AppealStatus.Pending, CreatedAt = now };
            db.Appeals.Add(appeal);
            Audit.Record(db, now, me, "account", "appeal.created", "appeal", appeal.Id.ToString(), sanction.Kind.ToString());
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { return Problem(StatusCodes.Status409Conflict, ProblemCodes.AppealNotAllowed, "This action can't be appealed."); }
            return Results.Created($"/api/me/appeals/{appeal.Id}", new AppealView(appeal.Id, sanction.Id, Wire(appeal.Status), now));
        });
        api.MapGet("/me/plan", async (ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            return denied ?? Results.Ok(await Entitlements.PlanAsync(accounts.Db!, current!.Profile!, clock.GetUtcNow(), cancellationToken));
        });

        MapAdmin(app);
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>The latest of a start time and optional later events (issue 217's "last interaction").</summary>
    /// <summary>
    /// What a request report keeps (D131). D533 (issue 838): the request's introduction too, when the reporter received it (it
    /// is the reported member's text); a reporter's own introduction isn't evidence about the other member.
    /// </summary>
    public static object RequestSnapshot(ConnectionRequest found, Guid reporter) => found.FromAccountId == reporter
        ? new { found.ModeId, Status = found.Status.ToString(), found.CreatedAt, FromReporter = true, Introduction = (string?)null }
        : new { found.ModeId, Status = found.Status.ToString(), found.CreatedAt, FromReporter = false, found.Introduction };

    private static DateTimeOffset Latest(DateTimeOffset start, params DateTimeOffset?[] later) =>
        later.Aggregate(start, (max, at) => at is { } value && value > max ? value : max);

    /// <summary>
    /// D131: a member reports a profile, a request between them, a bot, a conversation or a message. Optional text, an
    /// optional block in the same step, evidence preserved, reports about one account consolidated into its open case,
    /// urgent ones escalated at once. The reporter must be able to see the person or share a request or conversation with
    /// them; anything else reads as not available. D190: reporting stays open after a block, disconnect or the other
    /// account's deletion through the conversation or request they shared; a Serious Safety Incident category goes to the
    /// admin queue, is escalated every time and places a provisional legal hold over both accounts and their conversations.
    /// </summary>
    private static async Task<IResult> ReportAsync(NewReport request, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration,
        IEmailSender email, Evidence.EvidencePreservation evidence, Evidence.EvidenceKeys evidenceKeys, IHubContext<Connections.MessagesHub> hub,
        TimeProvider clock, ILoggerFactory logs, CancellationToken cancellationToken)
    {
        var (current, denied) = await MemberAsync(user, accounts, cancellationToken,policyExempt:true);
        if (denied is not null) return denied;
        var (db, me, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
        if (!Enum.TryParse<ReportSubject>(request.SubjectType, ignoreCase: true, out var subjectType) || !Enum.IsDefined(subjectType) || int.TryParse(request.SubjectType, out _))
            return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidReport, "Check what you're reporting.");
        if (!ReportPolicy.Supported(subjectType))
            return Problem(StatusCodes.Status400BadRequest, ProblemCodes.UnsupportedSubject, "That can't be reported yet.");
        if (request.Text is { Length: > ReportPolicy.TextMax })
            return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidReport, "Keep it under 2,000 characters.");
        if (request.Police is not null && !ReportPolicy.PoliceAnswers.Contains(request.Police) || request.PoliceReference is { Length: > ReportPolicy.PoliceReferenceMax }
            || request.MessageIds is { Count: > ReportPolicy.ChosenMessagesMax })
            return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidReport, "Check the police details and the messages you chose (up to 20).");
        var category = await db.ReportCategories.SingleOrDefaultAsync(c => c.Id == request.Category && c.Available, cancellationToken);
        if (category is null) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.UnknownCategory, "Pick a reason from the list.");
        // Issue 840 (D537): photos may be named only on a dedicated impersonation reason (up to 20, no repeats).
        if (!ReportPolicy.ClaimedPhotosAllowed(category.Id, request.PhotoIds))
            return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidReport, "Choose photos from this profile.");

        await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, me, cancellationToken);
        await using var barrier = await Retention.PreservationLease.ExclusiveAsync(db, cancellationToken);
        if (!await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == me && a.Status == AccountStatus.Active, cancellationToken)) return Results.Forbid();
        // Q212 (D517): no report images while the switch is off; the same neutral refusal as any image that can't be added.
        if (request.AttachmentIds is { Count: > 0 } && !ReportAttachmentEndpoints.Enabled(configuration)) return ReportAttachmentEndpoints.Invalid();
        // D499 (#86): the reporter's own images (up to 3), checked under the reporter's lifecycle lease so none is used twice.
        var (attachments, attachmentError) = await ReportAttachmentEndpoints.ForReportAsync(db, me, request.AttachmentIds, now, cancellationToken);
        if (attachmentError is not null) return attachmentError;
        MeetingSafetySession? meetingContext=null;
        if(request.MeetingSafetySessionId is{}meetingId)
        {
            meetingContext=await db.MeetingSafetySessions.AsNoTracking().SingleOrDefaultAsync(s=>s.Id==meetingId&&s.MemberId==me,cancellationToken);
            if(meetingContext is null)return Problem(404,ProblemCodes.NotAvailable,"That meeting context is unavailable.");
        }
        // Re-read all source content and eligibility only after obtaining disposal authority.
        // Resolve the subject account (its profile is gone after final deletion) and a snapshot of what the reporter saw.
        Guid? subjectId = null;
        MemberProfile? subject = null;
        object? snapshot = null;
        List<object> meetupPlans = [];
        List<(Guid[] Media, object Snapshot)> albumShares = [];
        var pairConversations = new List<Guid>();
        var retainedMedia = new List<Guid>();
        if (subjectType is ReportSubject.Profile or ReportSubject.Bot && Guid.TryParse(request.SubjectId, out var publicId))
        {
            subject = await db.MemberProfiles.SingleOrDefaultAsync(p => p.PublicId == publicId, cancellationToken);
            if (subject is not null && (subject.Bot != (subjectType == ReportSubject.Bot) || !await MayReportAsync(db, configuration, me, subject, cancellationToken)))
                subject = null;
            if (subject is not null) snapshot = new { subject.DisplayName, subject.About, subject.Bot };
        }
        else if (subjectType == ReportSubject.Request && Guid.TryParse(request.SubjectId, out var requestId))
        {
            var found = await db.ConnectionRequests.FindAsync([requestId], cancellationToken);
            if (found is not null && (found.FromAccountId == me || found.ToAccountId == me))
            {
                subject = await db.MemberProfiles.FindAsync([found.FromAccountId == me ? found.ToAccountId : found.FromAccountId], cancellationToken);
                snapshot = RequestSnapshot(found, me);
            }
        }
        else if (subjectType == ReportSubject.Photo && Guid.TryParse(request.SubjectId, out var photoId))
        {
            // Issue 467: a photo shown on another member's profile. Only an approved photo still placed on its owner's
            // profile (main or a mode, never album-only) can be reported, and only by someone who may report that member.
            // Like a chat photo (#41) it is kept by its media id and SHA-256; the object itself stays in the store.
            var photo = await db.MediaItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == photoId && i.Status == MediaStatus.Passed && i.RemovedAt == null && !i.AlbumOnly, cancellationToken);
            if (photo is not null && await db.MediaPlacements.AnyAsync(p => p.MediaId == photo.Id && p.AccountId == photo.AccountId, cancellationToken))
            {
                subject = await db.MemberProfiles.SingleOrDefaultAsync(p => p.AccountId == photo.AccountId, cancellationToken);
                if (subject is not null && (subject.Bot || !await MayReportAsync(db, configuration, me, subject, cancellationToken))) subject = null;
                if (subject is not null)
                {
                    retainedMedia.Add(photo.Id);
                    // D463 (PR 662 review): the caption the reporter saw, kept with the photo.
                    snapshot = new { subject.DisplayName, Photo = photo.Id, PhotoSha256 = Convert.ToHexStringLower(photo.Sha256), photo.Caption };
                }
            }
        }
        else if (subjectType == ReportSubject.SocialLink && Guid.TryParse(request.SubjectId, out var linkId))
        {
            // Issue 818 (D539): a social link or website on another member's profile. Only one this reporter can see now, in a
            // mode they can see the profile in (the profile view's own path decides), and kept by platform, URL and revision.
            var link = await db.SocialLinks.AsNoTracking().Include(l => l.Modes).SingleOrDefaultAsync(l => l.Id == linkId, cancellationToken);
            var owner = link is null ? null : await db.MemberProfiles.SingleOrDefaultAsync(p => p.AccountId == link.AccountId, cancellationToken);
            var reporter = await db.MemberProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.AccountId == me, cancellationToken);
            // The link shows only where the profile opens, so the profile view's rule (Traveller Search included) decides the modes.
            var opened = link is null || owner is null || reporter is null || owner.Bot ? null
                : await Profiles.ProfileEndpoints.OpensAsync(db, configuration, reporter, owner.PublicId, DateTimeOffset.UtcNow, cancellationToken);
            if (link is not null && owner is not null && reporter is not null && opened?.Modes is { Count: > 0 } open)
            {
                var modes = (request.Mode is { } asked ? [asked] : link.Modes.Select(m => m.ModeId).ToList()).Where(open.Contains).ToList();
                var seen = await Profiles.SocialLinkEndpoints.ShownAsync(db, Profiles.SocialLinkEndpoints.Enabled(configuration), reporter, owner, modes, cancellationToken);
                var mode = modes.FirstOrDefault(m => seen.GetValueOrDefault(m)?.Any(v => v.Platform == link.Platform) == true);
                if (mode is not null)
                {
                    subject = owner;
                    snapshot = new { owner.DisplayName, SocialLink = link.Id, link.Platform, link.Url, link.Revision, Mode = mode };
                }
            }
        }
        else if (subjectType == ReportSubject.Voice && Guid.TryParse(request.SubjectId, out var voiceId))
        {
            // D525 (Q208): an approved voice introduction, only while its owner shows it in a mode (with the switch on), by
            // someone who may report that member. Kept like a reported photo: its media id and SHA-256, and the written
            // introduction the reporter saw; the clip itself stays in the store.
            var clip = Media.VoiceIntroEndpoints.Enabled(configuration)
                ? await db.MediaItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == voiceId && i.Purpose == VoiceIntroPolicy.Purpose && i.Status == MediaStatus.Passed && i.RemovedAt == null, cancellationToken)
                : null;
            if (clip is not null && await db.VoiceIntroModes.AnyAsync(m => m.AccountId == clip.AccountId, cancellationToken))
            {
                subject = await db.MemberProfiles.SingleOrDefaultAsync(p => p.AccountId == clip.AccountId, cancellationToken);
                if (subject is not null && (subject.Bot || !await MayReportAsync(db, configuration, me, subject, cancellationToken))) subject = null;
                if (subject is not null)
                {
                    retainedMedia.Add(clip.Id);
                    snapshot = new { subject.DisplayName, Voice = clip.Id, VoiceSha256 = Convert.ToHexStringLower(clip.Sha256), Text = clip.Caption };
                }
            }
        }
        else if (subjectType is ReportSubject.Message or ReportSubject.Conversation && Guid.TryParse(request.SubjectId, out var itemId))
        {
            // D143 rules 10, 18–21: the member's own conversation (even after a block, a disconnect or the other's
            // deletion); a message must be the other person's. The evidence is the reported message and up to twenty
            // before it, the messages the reporter chose (D190), or the conversation's latest twenty-one; deleted messages
            // are included while their text is still kept (D165). Never in the audit.
            var message = subjectType == ReportSubject.Message ? await db.Messages.FindAsync([itemId], cancellationToken) : null;
            var conversation = await db.Conversations.FindAsync([message?.ConversationId ?? itemId], cancellationToken);
            if (conversation is not null && (conversation.PairLow == me || conversation.PairHigh == me)
                && (subjectType == ReportSubject.Conversation || message is not null && message.Kind != MessageKind.System && message.SenderAccountId != me))
            {
                subjectId = conversation.PairLow == me ? conversation.PairHigh : conversation.PairLow;
                subject = await db.MemberProfiles.FindAsync([subjectId], cancellationToken);
                var all = await db.Messages.Where(m => m.ConversationId == conversation.Id).OrderByDescending(m => m.SentAt).Take(500).ToListAsync(cancellationToken);
                var chosen = request.MessageIds is { Count: > 0 } picks ? all.Where(m => picks.Contains(m.Id)).OrderBy(m => m.SentAt).ToList() : null;
                if (chosen is not null && chosen.Count != request.MessageIds!.Distinct().Count())
                    return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidReport, "Choose messages from this conversation.");
                var kept = chosen ?? (message is not null ? MessagingPolicy.Evidence(all, message) : all.Take(MessagingPolicy.EvidenceBefore + 1).OrderBy(m => m.SentAt).ToList());
                // #41: a photo message is kept by its media id and SHA-256 (the object itself stays in the store, under any hold).
                var photoIds = kept.Where(m => m.MediaId is not null).Select(m => m.MediaId!.Value).ToList();
                retainedMedia.AddRange(photoIds);
                var hashes = await db.MediaItems.Where(i => photoIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => Convert.ToHexStringLower(i.Sha256), cancellationToken);
                // PR 583 review: a meet-up card keeps its plan (what, where, when, state) in the case, not only its note, so
                // the evidence survives retention deleting the carrying message. One item per plan: each stays far within the
                // snapshot column (a 120-character venue escapes to at most ~720), however many plans the chat holds.
                var meetupIds = kept.Where(m => m.MeetupId is not null).Select(m => m.MeetupId!.Value).ToList();
                if (meetupIds.Count > 0)
                    meetupPlans.AddRange(await db.Meetups.AsNoTracking().Where(x => meetupIds.Contains(x.Id)).OrderBy(x => x.CreatedAt)
                        .Select(x => new { Conversation = conversation.Id, x.MessageId, x.Category, x.Venue, x.StartsAt, x.DurationMinutes, Status = x.Status.ToString() })
                        .ToListAsync(cancellationToken));
                // D470 (PR 672 review): an album card has no body or photo of its own, so the album the other member shared is
                // kept as one `album-share` item per share: its name, mode and every photo in the share's snapshot (id, SHA-256,
                // adult or not, and whether the reporter could see it when reporting). Its photos join the case's retained media,
                // so stopping the share, removing a photo or deleting the album (which cascades the share rows) loses nothing.
                var albumMessageIds = kept.Where(m => m.Kind == MessageKind.Album && m.SenderAccountId != me).Select(m => m.Id).ToList();
                if (albumMessageIds.Count > 0)
                    foreach (var share in await db.AlbumShares.AsNoTracking().Where(s => albumMessageIds.Contains(s.MessageId) && s.RecipientAccountId == me)
                                 .OrderBy(s => s.CreatedAt).ToListAsync(cancellationToken))
                    {
                        var seen = (await Connections.MessagingEndpoints.SharedPhotosAsync(db, share,
                            await Connections.MessagingEndpoints.ShareAccessAsync(db, share, cancellationToken), cancellationToken)).Select(p => p.Media.Id).ToHashSet();
                        var photos = await (from i in db.AlbumShareItems.AsNoTracking()
                                            where i.ShareId == share.Id
                                            join m in db.MediaItems.AsNoTracking() on i.MediaId equals m.Id
                                            where m.AccountId == share.OwnerAccountId
                                            orderby i.Position
                                            select m).ToListAsync(cancellationToken);
                        retainedMedia.AddRange(photos.Select(p => p.Id));
                        albumShares.Add((photos.Select(p => p.Id).ToArray(), new
                        {
                            Conversation = conversation.Id, share.MessageId, Share = share.Id, share.AlbumName, share.ModeId, share.CreatedAt, share.StoppedAt,
                            Photos = photos.Select(p => new { Photo = p.Id, PhotoSha256 = Convert.ToHexStringLower(p.Sha256),
                                Explicit = AttachmentPolicy.InheritedRating(p) == ContentRating.Explicit, Seen = seen.Contains(p.Id) }).ToList(),
                        }));
                    }
                snapshot = new
                {
                    Conversation = conversation.Id, Reported = message?.Id, Chosen = chosen is not null, conversation.ClosedReason,
                    Messages = kept.Select(m => new { m.Id, Kind = Wire(m.Kind), FromSubject = m.Kind == MessageKind.System ? (bool?)null : m.SenderAccountId != me, m.SentAt, Deleted = m.DeletedAt is not null, Text = m.Kind == MessageKind.System ? ConversationEnding.ByOther : m.Body,
                        Photo = m.MediaId, PhotoSha256 = m.MediaId is { } p ? hashes.GetValueOrDefault(p) : null }).ToList(),
                };
            }
        }
        subjectId ??= subject?.AccountId;
        if (subjectId is not { } subjectAccount || subjectAccount == me
            || !await db.Accounts.AnyAsync(a => a.Id == subjectAccount && a.Realm == AccountRealm.Members, cancellationToken))
            return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That isn't available.");

        // Issue 840 (D537): the photos named must be ones shown on the reported member's own profile; anything else is one neutral refusal.
        var claimed = await ImpersonationReports.ClaimedPhotosAsync(db, subjectAccount, request.PhotoIds, cancellationToken);
        if (claimed is null) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidReport, "Choose photos from this profile.");
        var recent = await db.Reports.CountAsync(r => r.ReporterAccountId == me && r.Priority != ReportPriority.Urgent && r.CreatedAt > now - ReportPolicy.BurstWindow, cancellationToken);
        if (ReportPolicy.RateLimited(category.Priority, recent))
        {
            Audit.Record(db, now, me, "account", "report.rate-limited", "account", me.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return Problem(StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyRequests, "You've sent a lot of reports. Try again in a few minutes.");
        }
        var report = new Report
        {
            Id = Guid.NewGuid(), ReporterAccountId = me, SubjectAccountId = subjectAccount, SubjectType = subjectType, SubjectRef = request.SubjectId.Trim(),
            CategoryId = category.Id, Priority = category.Priority, Text = Clean(request.Text), CreatedAt = now, Police = category.Serious ? request.Police : null,
            SupportReference = SupportReference.New(),MeetingSafetySessionId=meetingContext?.Id,
        };
        // D190: a police reference is kept only sealed with the evidence key, and only for serious incidents.
        if (category.Serious && Clean(request.PoliceReference) is { } reference && evidenceKeys.CurrentVersion is { } version)
            report.PoliceReference = EvidenceSeal.Seal(version, evidenceKeys.Encryption[version], reference);
        // Q206 (D521): a report is sealed or not sent; never kept in plain text.
        if (evidenceKeys.CurrentVersion is null) return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.InvalidReport, "Reports can't be sent right now. Try again soon.");
        var item = await AttachAsync(db, report, subjectAccount, subject?.Employee == true, category.Serious, now, cancellationToken);
        await using var reportCase = await Retention.PreservationLease.CaseAsync(db,item.Id,cancellationToken);
        await using var reportTransaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Q206 (D521, #742): every snapshot this report captures is sealed into evidence_items; the case keeps references only.
        Evidence.ReportEvidence.SealReport(db, evidenceKeys, item.Id, report.Id, Wire(subjectType), JsonSerializer.Serialize(snapshot, SnapshotJson), retainedMedia.Distinct().ToArray(), now);
        ReportAttachmentEndpoints.Link(db, evidenceKeys, report, item.Id, attachments!, now, SnapshotJson);
        // Issue 840 (D537): the photos the reporter pointed to, sealed by id and SHA-256 with their media ids on the reference, so
        // staff open them with a purpose and retention keeps them with the case content (never shown to the reported member).
        if (claimed.Count > 0)
            Evidence.ReportEvidence.SealReport(db, evidenceKeys, item.Id, report.Id, ImpersonationReports.EvidenceKind,
                JsonSerializer.Serialize(ImpersonationReports.Snapshot(category.Id, claimed), SnapshotJson), [.. claimed.Select(p => p.Id)], now);
        foreach (var plan in meetupPlans)
            Evidence.ReportEvidence.SealReport(db, evidenceKeys, item.Id, report.Id, "meetup-plan", JsonSerializer.Serialize(plan, SnapshotJson), [], now);
        foreach (var (media, album) in albumShares)
            Evidence.ReportEvidence.SealReport(db, evidenceKeys, item.Id, report.Id, "album-share", JsonSerializer.Serialize(album, SnapshotJson), media, now);
        if(meetingContext is{}meeting)
        {
            var checkIns=await db.MeetingSafetyCheckIns.AsNoTracking().Where(c=>c.SessionId==meeting.Id).OrderBy(c=>c.DueAt).Select(c=>new{c.DueAt,c.GraceEndsAt,c.RespondedAt,c.Response,c.EscalatedAt}).ToListAsync(cancellationToken);
            Evidence.ReportEvidence.SealReport(db,evidenceKeys,item.Id,report.Id,"meeting-safety",JsonSerializer.Serialize(new{meetingSafetySessionId=meeting.Id,meeting.StartsAt,meeting.FinalCheckInAt,meeting.TimeZoneId,meeting.VenueOrArea,status=MeetingSafetyPolicy.State(meeting.Status),meeting.ClosedAt,checkIns},SnapshotJson),[],now);
        }
        // Issue 188 (D411, D420): a sensitive report also gets an item in the helpdesk's Trust & Safety group. Queued here, in the
        // report's own transaction, and raised by SafetyHandoffJob, so the helpdesk being down never loses or delays the report.
        if (category.Serious)
            db.SafetyHandoffs.Add(new SafetyHandoff { Id = Guid.NewGuid(), ReportId = report.Id, CaseId = item.Id, CategoryId = category.Id, State = SafetyHandoffState.Pending, NextAttemptAt = now, CreatedAt = now });
        Audit.Record(db, now, me, "account", category.Serious ? "report.serious" : "report.created", "moderation-case", item.Id.ToString(), $"{category.Id}:{category.Priority}");
        // D487 (issue 719): the reporter's own "we've received your report" centre item, in the report's transaction, so it exists
        // exactly when the report does (a retried or rolled-back attempt leaves none; the dedupe key is the report). Ids only:
        // no actor or mode, so it never names or points to the reported member. Centre only: nothing is pushed or emailed.
        db.Notifications.Add(new Notification { Id = Guid.NewGuid(), AccountId = me, Kind = NotificationKind.ReportReceived, SubjectId = report.Id,
            CreatedAt = now, UpdatedAt = now, DedupeKey = ReportReceivedNotice.Dedupe(report.Id) });
        var closed = new List<Conversation>();
        if (request.Block) await Connections.RequestEndpoints.AddBlockAsync(db, me, subjectAccount, now, cancellationToken, closed);
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException)
        {
            // A concurrent report opened the case first; join it only after releasing the failed transaction/leases.
            await reportTransaction.RollbackAsync(cancellationToken);
            await reportTransaction.DisposeAsync();
            db.ChangeTracker.Clear();
            await reportCase.DisposeAsync();
            await barrier.DisposeAsync();
            await lifecycle.DisposeAsync();
            return await ReportAsync(request, user, accounts, configuration, email, evidence, evidenceKeys, hub, clock, logs, cancellationToken);
        }
        // New report/checkpoint baseline commits with evidence and optional block; no historical notification backfill.
        await ReportOutcomeCapture.InTransactionAsync(db,item.Id,now,cancellationToken);
        await reportTransaction.CommitAsync(cancellationToken);
        await reportTransaction.DisposeAsync();
        await reportCase.DisposeAsync();
        // #82: a block closes the conversation for both members' open chat windows at once.
        if (category.Serious)
        {
            // A preservation failure never loses the member's report: it is logged and audited for staff to place the hold.
            try { await PreserveAsync(db, evidence, item, me, subjectAccount, category.Id, now, logs, cancellationToken); }
            catch (Exception error) when (error is DbUpdateException or InvalidOperationException)
            {
                logs.CreateLogger("Swoovr.Api.Moderation").LogError(error, "Serious case {Case}: preservation failed.", item.Id);
                db.ChangeTracker.Clear();
                item = (await db.ModerationCases.FindAsync([item.Id], cancellationToken))!;
                Audit.Record(db, now, null, "system", "hold.failed", "moderation-case", item.Id.ToString());
                await db.SaveChangesAsync(cancellationToken);
            }
            // Every serious report is escalated, even into a case already escalated and acknowledged.
            (item.EscalatedAt, item.AcknowledgedAt, item.AcknowledgedBy) = (null, null, null);
        }
        var escalate = item.Priority == ReportPriority.Urgent && item.EscalatedAt is null;
        if (escalate)
        {
            item.EscalatedAt = now;
            Audit.Record(db, now, null, "system", "case.escalation-requested", "moderation-case", item.Id.ToString());
            await db.SaveChangesAsync(cancellationToken); // Ack reset/intent commits before external notification effects.
        }
        await barrier.DisposeAsync();
        await lifecycle.DisposeAsync();
        await MemberMutationAuthority.ReleaseForEffectsAsync(accounts.Services);
        await Connections.MessagingEndpoints.PushClosedAsync(hub, closed, cancellationToken);
        if (escalate)
            await EscalateAsync(db, item, category.Id, category.Serious, configuration, email, now, logs, cancellationToken);
        // D518 (Q213): a blocked image the report named now opens or joins the case and hold on the reported member, with the
        // reporter recorded as the source; nothing is placed on the reporter. The report stands whatever happens here: the
        // media recovery sweep retries (Link made it due) and the response is the same as for any report.
        foreach (var blocked in attachments!.Where(a => a.Status == MediaStatus.Blocked).Select(a => a.Id).ToList())
            try { await accounts.Services.GetRequiredService<Swoovr.Api.Media.MediaPipeline>().RecoverBlockedAsync(blocked, now, cancellationToken); }
            catch (Exception error) when (error is DbUpdateException or InvalidOperationException or IOException or HttpRequestException)
            {
                logs.CreateLogger("Swoovr.Api.Moderation").LogWarning("Report {Report}: a report image's preservation is left to the recovery sweep ({Error}).", report.Id, error.GetType().Name);
                db.ChangeTracker.Clear();
            }
        return Results.Created($"/api/me/reports/{report.Id}", new MyReportView(report.Id, Wire(subjectType), category.Id, ReportPolicy.ReporterStatus(item.Status), now,
            null, category.Serious, report.SupportReference));
    }

    /// <summary>
    /// D190: a serious report places a provisional legal hold (Swoovr is the authoriser, `legal` confirms or releases it
    /// within 30 days) over the reporter, the reported account and their conversations; a later serious report on the
    /// same case and pair captures again instead of opening another hold. Without an evidence key nothing is held and
    /// the audit says so.
    /// </summary>
    private static async Task PreserveAsync(SwoovrDbContext db, Evidence.EvidencePreservation evidence, ModerationCase item, Guid reporter, Guid subject,
        string category, DateTimeOffset now, ILoggerFactory logs, CancellationToken cancellationToken)
    {
        if (!evidence.Configured)
        {
            Audit.Record(db, now, null, "system", "hold.not-placed", "moderation-case", item.Id.ToString(), "no-evidence-key");
            await db.SaveChangesAsync(cancellationToken);
            logs.CreateLogger("Swoovr.Api.Moderation").LogWarning("Serious case {Case}: no evidence key, nothing preserved.", item.Id);
            return;
        }
        var (low, high) = ConnectionRequest.Pair(reporter, subject);
        var conversations = await db.Conversations.Where(c => c.PairLow == low && c.PairHigh == high).Select(c => c.Id).ToListAsync(cancellationToken);
        var existing = await (from h in db.LegalHolds join s in db.LegalHoldScopes on h.Id equals s.HoldId
                              where h.CaseId == item.Id && h.Source == "serious-incident" && h.Status != LegalHoldStatus.Released
                                    && s.Kind == HoldScopeKind.Account && s.TargetId == reporter select h).FirstOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            await evidence.CaptureAsync(existing, null, now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        // No conversation yet: hold the two accounts without narrowing to conversations.
        await Evidence.LegalHoldEndpoints.PlaceAsync(db, evidence, AccountRole.Unknown, null, $"Serious Safety Incident report ({category}), case {item.Id}",
            [reporter, subject], conversations, null, null, null, "Release when the case is resolved and no investigation or request needs the records.",
            item.Id, "serious-incident", now, cancellationToken);
    }

    /// <summary>A member may report someone they can see (exactly the profile view's rule), someone they share any request with, or someone who blocked them after one.</summary>
    private static async Task<bool> MayReportAsync(SwoovrDbContext db, IConfiguration configuration, Guid me, MemberProfile subject, CancellationToken cancellationToken)
    {
        var (low, high) = ConnectionRequest.Pair(me, subject.AccountId);
        if (await db.ConnectionRequests.AnyAsync(r => r.PairLow == low && r.PairHigh == high, cancellationToken)) return true;
        if (await db.Conversations.AnyAsync(c => c.PairLow == low && c.PairHigh == high, cancellationToken)) return true;
        // Otherwise exactly when the profile would open for them: the profile view's own rule (ProfileEndpoints.OpensAsync, D448),
        // so blocks, paused or hidden profiles, shared modes and the market reach all apply, Traveller Search before arrival
        // included (D142; Codex P2 on PR 885: it was missing here, so a traveller couldn't report a profile they could see).
        var viewer = await db.MemberProfiles.SingleAsync(p => p.AccountId == me, cancellationToken);
        return await Profiles.ProfileEndpoints.OpensAsync(db, configuration, viewer, subject.PublicId, DateTimeOffset.UtcNow, cancellationToken) is not null;
    }

    /// <summary>Joins the subject's open case or opens one; staff-affiliated subjects and serious incidents go to the admin queue (D134, D190).</summary>
    private static async Task<ModerationCase> AttachAsync(SwoovrDbContext db, Report report, Guid subject, bool employee, bool serious, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var item = await db.ModerationCases.SingleOrDefaultAsync(c => c.SubjectAccountId == subject
            && (c.Status == CaseStatus.Open || c.Status == CaseStatus.UnderReview), cancellationToken);
        if (item is null)
        {
            item = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = subject, Status = CaseStatus.Open, Priority = report.Priority, CreatedAt = now };
            db.ModerationCases.Add(item);
        }
        item.Priority = ReportPolicy.Max(item.Priority, report.Priority);
        item.Queue = ReportPolicy.QueueFor(employee || item.Queue == CaseQueue.Admin, serious);
        item.UpdatedAt = now;
        report.CaseId = item.Id;
        db.Reports.Add(report);
        return item;
    }

    /// <summary>
    /// D135: urgent reports go at once to SWOOVR_ESCALATION_EMAIL (configuration `Moderation:EscalationEmail`, never
    /// committed) and the case stays awaiting acknowledgement. The email carries ids and the category only.
    /// </summary>
    internal static async Task EscalateAsync(SwoovrDbContext db, ModerationCase item, string category, bool serious, IConfiguration configuration, IEmailSender email,
        DateTimeOffset now, ILoggerFactory logs, CancellationToken cancellationToken)
    {
        // D159: the primary and backup contacts (Moderation:EscalationEmail and Moderation:EscalationBackupEmail, from
        // SWOOVR_ESCALATION_EMAIL and SWOOVR_ESCALATION_BACKUP_EMAIL); the same address twice is sent once.
        var to = configuration["Moderation:EscalationEmail"];
        var sent = false;
        foreach (var address in new[] { to, configuration["Moderation:EscalationBackupEmail"] }.Where(a => !string.IsNullOrWhiteSpace(a))
                     .Select(a => a!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
            sent |= await email.SendAsync(new EmailMessage(address, serious ? "Swoovr serious safety incident: acknowledgement needed" : "Swoovr urgent report: acknowledgement needed",
                $"""
                {(serious ? "A Serious Safety Incident report needs review now. If anyone may be in immediate danger, act before routine work. Evidence is preserved under a provisional legal hold." : "An urgent report needs review.")}

                Case: {item.Id}
                Category: {category}
                Queue: {item.Queue}

                Open the Swoovr admin app and acknowledge the case. It stays open until someone does.
                """,
                // Issue 355 (12-staff-urgent-report, approved): ids and the category only.
                EscalationHtml(EmailBranding.Read(key => configuration[key]), serious, item.Id, category, item.Queue.ToString())), cancellationToken);
        item.EscalatedAt = now;
        Audit.Record(db, now, null, "system", sent ? "case.escalated" : "case.escalation-failed", "moderation-case", item.Id.ToString(),
            string.IsNullOrWhiteSpace(to) ? "unconfigured" : null);
        await db.SaveChangesAsync(cancellationToken);
        if (!sent) logs.CreateLogger("Swoovr.Api.Moderation").LogWarning("Urgent case {Case} was not emailed.", item.Id);
    }

    /// <summary>Issue 355 (08-account-notice, approved): the notice itself is only shown inside Swoovr.</summary>
    public static string NoticeHtml(EmailBranding branding) =>
        EmailHtml.Page(branding, "Sign in and open Me to read it.", "There's a notice about your account",
            EmailHtml.P("There's a new notice about your Swoovr account. Sign in to Swoovr and open **Me** to read it.")
            + EmailHtml.Button("Open Swoovr", branding.Member("/account")),
            EmailHtml.MemberFooter);

    /// <summary>Issue 355 (12-staff-urgent-report): shared by urgent reports and media preservation.</summary>
    public static string EscalationHtml(EmailBranding branding, bool serious, Guid caseId, string category, string queue, string? extra = null) =>
        EmailHtml.Page(branding, "Open the Swoovr admin app and acknowledge the case.",
            serious ? "Serious safety incident: acknowledgement needed" : "Urgent report: acknowledgement needed",
            (serious ? EmailHtml.Note("A Serious Safety Incident report needs review now. If anyone may be in immediate danger, act before routine work. Evidence is preserved under a provisional legal hold.", strong: true)
                     : EmailHtml.P("An urgent report needs review."))
            + EmailHtml.Facts(("Case", caseId.ToString()), ("Category", category), ("Queue", queue))
            + EmailHtml.Button("Open Swoovr Admin", branding.Admin("/cases/" + caseId))
            + EmailHtml.P("Acknowledge the case in the admin app. It stays open until someone does." + (extra is null ? "" : " " + extra)),
            EmailHtml.StaffFooter);

    private static async Task<List<NoticeView>> NoticesAsync(SwoovrDbContext db, Guid account, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var notices = await db.MemberNotices.Where(n => n.AccountId == account).OrderByDescending(n => n.CreatedAt).Take(50).ToListAsync(cancellationToken);
        var ids = notices.Where(n => n.SanctionId is not null).Select(n => n.SanctionId!.Value).Distinct().ToList();
        var sanctions = await db.Sanctions.Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, cancellationToken);
        var appeals = await db.Appeals.Where(a => ids.Contains(a.SanctionId)).ToDictionaryAsync(a => a.SanctionId, cancellationToken);
        return notices.Select(n => new NoticeView(n.Id, Wire(n.Kind), n.CreatedAt, n.ReadAt is not null,
            n.SanctionId is { } sid && sanctions.TryGetValue(sid, out var s)
                ? new SanctionNoticeView(s.Id, Wire(s.Kind), s.Reason, s.StartsAt, s.EndsAt, Enforcement.Live(s, now), s.HideFromDiscovery, s.NoNewRequests, s.NoMessages,
                    ModerationPolicy.MayAppeal(s, account, appeals.ContainsKey(s.Id), now), appeals.TryGetValue(s.Id, out var a) ? Wire(a.Status) : null)
                : null)).ToList();
    }

    /// <summary>D135: an in-app notice, and a short email that says only that there is one (Mailpit locally).</summary>
    private static async Task NotifyAsync(SwoovrDbContext db, IEmailSender email, EmailBranding branding, Guid account, NoticeKind kind, Guid? sanction, DateTimeOffset now, CancellationToken cancellationToken, Retention.PreservationLease? barrier = null)
    {
        var notice = new MemberNotice { Id = Guid.NewGuid(), AccountId = account, Kind = kind, SanctionId = sanction, CreatedAt = now };
        db.MemberNotices.Add(notice);
        // #49: account notices also appear in the notification centre (never pushed: this email already tells them).
        db.Notifications.Add(new Notification { Id = Guid.NewGuid(), AccountId = account, Kind = NotificationKind.Account, SubjectId = notice.Id, CreatedAt = now, UpdatedAt = now });
        await db.SaveChangesAsync(cancellationToken);
        var address = await db.Accounts.Where(a => a.Id == account).Select(a => a.Email).SingleOrDefaultAsync(cancellationToken);
        if (barrier is not null) await barrier.DisposeAsync();
        if (address is not null)
            await email.SendAsync(new EmailMessage(address, "A notice about your Swoovr account",
                """
                There's a new notice about your Swoovr account. Sign in to Swoovr and open Me to read it.

                — Swoovr (RePass Cloud Pty Ltd)
                """,
                // Issue 355 (08-account-notice, approved): the notice itself is only shown inside Swoovr.
                NoticeHtml(branding)), cancellationToken);
    }

    private static void MapAdmin(WebApplication app)
    {
        var admin = app.MapGroup("/api/admin").RequireAuthorization().AddEndpointFilter<Retention.ModerationLifecycleFilter>();

        admin.MapGet("/cases", async (string? queue, string? status, string? q, ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var query = db.ModerationCases.AsQueryable();
            var excluded = StaffAccessEndpoints.ExcludedSubjects(db,current!.Account!.Id);
            query = query.Where(c => !excluded.Contains(c.SubjectAccountId)
                && !db.Reports.Any(r => r.CaseId == c.Id && excluded.Contains(r.ReporterAccountId))
                && !db.Set<TextHarmReview>().Any(r=>r.CaseId==c.Id&&r.RelatedAccountIds.Any(person=>excluded.Contains(person))));
            // Support never sees the admin queue (D134).
            if (current!.StaffRole != AccountRole.Admin) query = query.Where(c => c.Queue == CaseQueue.Support);
            // D489 (DEFAULT, #721): a member's SW- reference finds its report's case whatever its status or queue tab,
            // with the support lookup's rules (support never sees an admin-queue case) and the conflict filter above. q is
            // only ever a reference: one that isn't valid finds nothing, never the whole queue.
            if (await SupportReferenceSearch.CasesAsync(db, q, current.StaffRole == AccountRole.Admin, cancellationToken) is { } referenced)
            {
                var found = await query.Where(c => referenced.Contains(c.Id)).OrderByDescending(c => c.Priority).ThenBy(c => c.CreatedAt).ToListAsync(cancellationToken);
                return Results.Ok(await SummariesAsync(db, found, cancellationToken));
            }
            if (current.StaffRole == AccountRole.Admin && Enum.TryParse<CaseQueue>(queue, true, out var chosen)) query = query.Where(c => c.Queue == chosen);
            // Q207 (D522): "awaiting-sign-off" lists cases with a decision waiting for sign-off.
            query = status == "all" ? query : status == "awaiting-sign-off" ? query.Where(c => db.CaseSignOffs.Any(o => o.CaseId == c.Id && o.State == CaseSignOffState.Proposed))
                : Enum.TryParse<CaseStatus>(status, true, out var s) ? query.Where(c => c.Status == s)
                : query.Where(c => c.Status == CaseStatus.Open || c.Status == CaseStatus.UnderReview);
            var cases = await query.OrderByDescending(c => c.Priority).ThenBy(c => c.CreatedAt).Take(200).ToListAsync(cancellationToken);
            return Results.Ok(await SummariesAsync(db, cases, cancellationToken));
        });
        admin.MapGet("/cases/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, item, denied) = await CaseAsync(user, accounts, id, cancellationToken, read: true);
            return denied ?? Results.Ok(await DetailAsync(accounts.Db!, accounts.Services.GetRequiredService<Evidence.EvidenceKeys>(), current!, item!, clock.GetUtcNow(), cancellationToken));
        });
        admin.MapPost("/cases/{id:guid}/{step:regex(^(review|acknowledge|close)$)}", async (Guid id, string step, ClaimsPrincipal user, AccountResolver accounts,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, item, denied) = await CaseAsync(user, accounts, id, cancellationToken);
            if (denied is not null) return denied;
            var (db, now) = (accounts.Db!, clock.GetUtcNow());
            // Serialize the pending-candidate check and case state change with durable inspection.
            await using var reviewBarrier=await Retention.PreservationLease.ExclusiveAsync(db,cancellationToken);
            await db.Entry(item!).ReloadAsync(cancellationToken);
            var subject = await db.MemberProfiles.FindAsync([item!.SubjectAccountId], cancellationToken);
            var refusal = ModerationPolicy.Check(ModerationAction.Acknowledge, current!.StaffRole, subject?.Employee == true || item.Queue == CaseQueue.Admin,
                await OwnAccountAsync(db, current.Account!.Id, item.SubjectAccountId, cancellationToken));
            if (refusal != ModerationRefusal.None) return Refused(refusal);
            await using var outcomeCase=await Retention.PreservationLease.CaseAsync(db,id,cancellationToken);
            await using var outcomeTransaction=step=="close"?await db.Database.BeginTransactionAsync(cancellationToken):null;
            switch (step)
            {
                case "review" when item.Status == CaseStatus.Open: item.Status = CaseStatus.UnderReview; break;
                case "acknowledge" when item.EscalatedAt is not null && item.AcknowledgedAt is null: (item.AcknowledgedAt, item.AcknowledgedBy) = (now, current.Account.Id); break;
                // Q207 (D522): a case about staff closes only after a signed-off decision, with nothing left waiting.
                case "close" when item.Status != CaseStatus.Closed && CaseSignOffPolicy.Required(await AboutStaffAsync(db, item.SubjectAccountId, cancellationToken))
                    && (!await db.CaseSignOffs.AnyAsync(o => o.CaseId == id && o.State == CaseSignOffState.Approved, cancellationToken)
                        || await db.CaseSignOffs.AnyAsync(o => o.CaseId == id && o.State == CaseSignOffState.Proposed, cancellationToken)):
                    return Problem(StatusCodes.Status409Conflict, ProblemCodes.SignOffRequired, "A case about a staff member closes after a decision signed off by an admin and the Trust and Safety Leader.");
                case "close" when item.Status != CaseStatus.Closed:
                    if(await db.Set<TextHarmReview>().AnyAsync(r=>r.CaseId==id&&r.ReviewedAt==null,cancellationToken))
                        return Problem(StatusCodes.Status409Conflict,ProblemCodes.InvalidRequest,"Review pending text candidates before closing this case.");
                    if (item.EscalatedAt is not null && item.AcknowledgedAt is null)
                        return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "Acknowledge the urgent report first.");
                    // D465 (PR 650 review): a returning-member match added while this close was on its way is never closed unseen.
                    if ((await ReturningMatch.AddedSinceAsync(db, id, item.MatchSignals, cancellationToken)).Count > 0)
                        return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "A returning-member match was just added to this case. Review it before closing.");
                    (item.Status, item.ClosedAt, item.ClosedBy) = (CaseStatus.Closed, now, current.Account.Id);
                    break;
                default: return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "That step doesn't apply to this case now.");
            }
            item.UpdatedAt = now;
            Audit.Record(db, now, current.Account.Id, "account", "case." + step, "moderation-case", item.Id.ToString(), current.StaffRole.ToString());
            await db.SaveChangesAsync(cancellationToken);
            if(outcomeTransaction is not null)
            {
                await ReportOutcomeCapture.InTransactionAsync(db,id,now,cancellationToken);
                await outcomeTransaction.CommitAsync(cancellationToken);
                await outcomeTransaction.DisposeAsync();
            }
            return Results.Ok(await DetailAsync(db, accounts.Services.GetRequiredService<Evidence.EvidenceKeys>(), current!, item, now, cancellationToken));
        });
        admin.MapPost("/cases/{id:guid}/actions", async (Guid id, ModerationActionRequest request, ClaimsPrincipal user, AccountResolver accounts, IEmailSender email,
            TimeProvider clock, HttpContext context, CancellationToken cancellationToken) =>
        {
            var (current, item, denied) = await CaseAsync(user, accounts, id, cancellationToken);
            if (denied is not null) return denied;
            var (db, now) = (accounts.Db!, clock.GetUtcNow());
            if (item!.Status == CaseStatus.Closed) return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "This case is closed.");
            var result = await ActAsync(db, email, EmailBranding.Read(key => accounts.Services.GetRequiredService<IConfiguration>()[key]), current!, item.SubjectAccountId, item, request, now, cancellationToken, Retention.ModerationLifecycleFilter.Current(context), accounts.Services.GetRequiredService<RegistryPopulation>(),accounts.Services.GetRequiredService<ModerationTransparencyRecorder>());
            // Q207 (D522): a proposal (202) answers with the case as it now stands, like an applied action.
            if (result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status202Accepted })
                return Results.Json(await DetailAsync(db, accounts.Services.GetRequiredService<Evidence.EvidenceKeys>(), current!, item, now, cancellationToken), statusCode: StatusCodes.Status202Accepted);
            if (result is not null) return result;
            return Results.Ok(await DetailAsync(db, accounts.Services.GetRequiredService<Evidence.EvidenceKeys>(), current!, item, now, cancellationToken));
        });
        // Q207 (D522): one reviewer owns a case by claiming it; they or an admin release it.
        admin.MapPost("/cases/{id:guid}/{step:regex(^(claim|release)$)}", async (Guid id, string step, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, item, denied) = await CaseAsync(user, accounts, id, cancellationToken, read: true);
            if (denied is not null) return denied;
            var (db, now, me) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            await using var lease = await Retention.PreservationLease.CaseAsync(db, id, cancellationToken);
            await db.Entry(item!).ReloadAsync(cancellationToken);
            if (item!.Status == CaseStatus.Closed) return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "This case is closed.");
            if (step == "claim")
            {
                if (item.AssignedTo is { } owner && owner != me) return Problem(StatusCodes.Status409Conflict, ProblemCodes.CaseAssigned, "Another reviewer has this case.");
                if (await OwnAccountAsync(db, me, item.SubjectAccountId, cancellationToken)) return StaffAccessEndpoints.Conflict();
                (item.AssignedTo, item.AssignedAt) = (me, now);
            }
            else
            {
                if (item.AssignedTo is null) return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "Nobody has this case.");
                if (item.AssignedTo != me && !current.Allows(AccountRole.Admin)) return Problem(StatusCodes.Status409Conflict, ProblemCodes.CaseAssigned, "Only the reviewer or an admin can release this case.");
                (item.AssignedTo, item.AssignedAt) = (null, null);
            }
            item.UpdatedAt = now;
            Audit.Record(db, now, me, "account", "case." + step, "moderation-case", id.ToString(), current.StaffRole.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(await DetailAsync(db, accounts.Services.GetRequiredService<Evidence.EvidenceKeys>(), current, item, now, cancellationToken));
        });
        // Q207 (D522): an admin and the Trust and Safety Leader approve (or either rejects) a decision proposed on a case about staff.
        // The approval that completes it runs the decision, under the approver's own session checks, in one transaction.
        admin.MapPost("/cases/{id:guid}/sign-offs/{signOffId:guid}/{decision:regex(^(approve|reject)$)}", async (Guid id, Guid signOffId, string decision, ClaimsPrincipal user,
            AccountResolver accounts, IEmailSender email, TimeProvider clock, HttpContext context, CancellationToken cancellationToken) =>
        {
            var (current, item, denied) = await CaseAsync(user, accounts, id, cancellationToken, read: true);
            if (denied is not null) return denied;
            var (db, now, me) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            if (await OwnAccountAsync(db, me, item!.SubjectAccountId, cancellationToken)) return StaffAccessEndpoints.Conflict();
            await using var lease = await Retention.PreservationLease.CaseAsync(db, id, cancellationToken);
            await db.Entry(item).ReloadAsync(cancellationToken);
            var signOff = await db.CaseSignOffs.SingleOrDefaultAsync(o => o.Id == signOffId && o.CaseId == id, cancellationToken);
            if (signOff is null) return Results.NotFound();
            await db.Entry(signOff).ReloadAsync(cancellationToken);
            var isAdmin = current.Allows(AccountRole.Admin);
            var isLeader = isAdmin && current.Account.TrustSafetyLeader;
            if (decision == "reject")
            {
                var refusal = CaseSignOffPolicy.Reject(signOff, me, isAdmin, isLeader);
                if (refusal != SignOffRefusal.None) return SignOffRefused(refusal);
                (signOff.State, signOff.RejectedBy, signOff.DecidedAt, item.UpdatedAt) = (CaseSignOffState.Rejected, me, now, now);
                Audit.Record(db, now, me, "account", "case.sign-off-rejected", "moderation-case", id.ToString(), signOff.Id.ToString());
                await db.SaveChangesAsync(cancellationToken);
                return Results.Ok(await DetailAsync(db, accounts.Services.GetRequiredService<Evidence.EvidenceKeys>(), current, item, now, cancellationToken));
            }
            var noOtherAdmin = isLeader && await NoOtherAdminAsync(db, signOff.ProposedBy, me, item.Id, item.SubjectAccountId, cancellationToken);
            var (why, asAdmin, asLeader) = CaseSignOffPolicy.Approve(signOff, me, isAdmin, isLeader, noOtherAdmin);
            if (why != SignOffRefusal.None) return SignOffRefused(why);
            if (asAdmin) (signOff.AdminApprovedBy, signOff.AdminApprovedAt) = (me, now);
            if (asLeader) (signOff.LeaderApprovedBy, signOff.LeaderApprovedAt) = (me, now);
            Audit.Record(db, now, me, "account", "case.sign-off-approved", "moderation-case", id.ToString(), $"{signOff.Id}:{(asAdmin && asLeader ? "admin+leader" : asLeader ? "leader" : "admin")}");
            if (!CaseSignOffPolicy.Complete(signOff))
            {
                await db.SaveChangesAsync(cancellationToken);
                return Results.Ok(await DetailAsync(db, accounts.Services.GetRequiredService<Evidence.EvidenceKeys>(), current, item, now, cancellationToken));
            }
            (signOff.State, signOff.DecidedAt) = (CaseSignOffState.Approved, now);
            var request = JsonSerializer.Deserialize<ModerationActionRequest>(signOff.Request, SignOffJson)!;
            // Saved with the decision in its own transaction; a refusal (for example a stale sign-in) leaves the approval unsaved.
            var result = await ActAsync(db, email, EmailBranding.Read(key => accounts.Services.GetRequiredService<IConfiguration>()[key]), current, item.SubjectAccountId, item, request, now, cancellationToken,
                Retention.ModerationLifecycleFilter.Current(context), accounts.Services.GetRequiredService<RegistryPopulation>(), accounts.Services.GetRequiredService<ModerationTransparencyRecorder>(), signOff);
            if (result is not null) { db.ChangeTracker.Clear(); return result; }
            return Results.Ok(await DetailAsync(db, accounts.Services.GetRequiredService<Evidence.EvidenceKeys>(), current, item, now, cancellationToken));
        });
        // Actions on an account without a report (for example after a support contact) follow the same rules.
        admin.MapPost("/accounts/{id:guid}/sanctions", async (Guid id, ModerationActionRequest request, ClaimsPrincipal user, AccountResolver accounts, IEmailSender email,
            TimeProvider clock, HttpContext context, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            if (await db.MemberProfiles.FindAsync([id], cancellationToken) is null) return Results.NotFound();
            if (request.Action == "dismiss") return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Nothing to dismiss.");
            return await ActAsync(db, email, EmailBranding.Read(key => accounts.Services.GetRequiredService<IConfiguration>()[key]), current!, id, null, request, clock.GetUtcNow(), cancellationToken, Retention.ModerationLifecycleFilter.Current(context), accounts.Services.GetRequiredService<RegistryPopulation>(),accounts.Services.GetRequiredService<ModerationTransparencyRecorder>()) ?? Results.Ok(await SummaryAsync(db, id, clock.GetUtcNow(), cancellationToken));
        });
        admin.MapPost("/sanctions/{id:guid}/lift", async (Guid id, LiftRequest request, ClaimsPrincipal user, AccountResolver accounts, IEmailSender email,
            TimeProvider clock, HttpContext context, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var (db, now) = (accounts.Db!, clock.GetUtcNow());
            var sanction = await db.Sanctions.FindAsync([id], cancellationToken);
            if (sanction is null) return Results.NotFound();
            if (!Enforcement.Live(sanction, now)) return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "This action has already ended.");
            if (sanction.Kind == SanctionKind.Termination) return Problem(409, ProblemCodes.InvalidRequest, "Use the restricted account reinstatement workflow to reconcile identifier restrictions.");
            var subject = await db.MemberProfiles.FindAsync([sanction.AccountId], cancellationToken);
            var refusal = ModerationPolicy.Check(ModerationAction.Lift, current!.StaffRole, subject?.Employee == true,
                await OwnAccountAsync(db, current.Account!.Id, sanction.AccountId, cancellationToken), reason: request.Reason, lifting: sanction);
            if (refusal != ModerationRefusal.None) return Refused(refusal);
            await using var outcomeCase=sanction.CaseId is{}caseId?await Retention.PreservationLease.CaseAsync(db,caseId,cancellationToken):null;
            await using var outcomeTransaction=await db.Database.BeginTransactionAsync(cancellationToken);
            (sanction.LiftedAt, sanction.LiftedBy) = (now, current.Account.Id);
            Audit.Record(db, now, current.Account.Id, "account", "sanction.lifted", "sanction", sanction.Id.ToString(),
                current.StaffRole + (AccountReasons.Valid(AccountReasons.Lift, request.Reason) ? ":" + request.Reason : ""));
            await db.SaveChangesAsync(cancellationToken);
            if(sanction.CaseId is{}sourceCase)await ReportOutcomeCapture.InTransactionAsync(db,sourceCase,now,cancellationToken);
            await outcomeTransaction.CommitAsync(cancellationToken);
            await outcomeTransaction.DisposeAsync();
            if(outcomeCase is not null)await outcomeCase.DisposeAsync();
            await NotifyAsync(db, email, EmailBranding.Read(key => accounts.Services.GetRequiredService<IConfiguration>()[key]), sanction.AccountId, NoticeKind.SanctionLifted, sanction.Id, now, cancellationToken, Retention.ModerationLifecycleFilter.Current(context));
            return Results.Ok(View(sanction, now));
        });

        admin.MapGet("/appeals", async (string? status, ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var wanted = Enum.TryParse<AppealStatus>(status, true, out var s) ? s : AppealStatus.Pending;
            var excluded = StaffAccessEndpoints.ExcludedSubjects(db,current!.Account!.Id);
            var rows = await (from a in db.Appeals
                              join sanction in db.Sanctions on a.SanctionId equals sanction.Id
                              join p in db.MemberProfiles on a.AccountId equals p.AccountId
                              where a.Status == wanted && (current!.StaffRole == AccountRole.Admin || !p.Employee && sanction.CreatedByRole != AccountRole.Admin)
                                  && !excluded.Contains(a.AccountId)
                                  && !db.Reports.Any(r => r.CaseId == sanction.CaseId && excluded.Contains(r.ReporterAccountId))
                              orderby a.CreatedAt
                              select new AppealAdminView(a.Id, a.SanctionId, a.AccountId, sanction.Kind.ToString(), a.Text, a.Status.ToString(), a.CreatedAt, a.DecidedBy, a.DecidedAt))
                .Take(200).ToListAsync(cancellationToken);
            return Results.Ok(rows.Select(r => r with { SanctionKind = JsonNamingPolicy.CamelCase.ConvertName(r.SanctionKind), Status = JsonNamingPolicy.CamelCase.ConvertName(r.Status) }).ToList());
        });
        admin.MapPost("/appeals/{id:guid}/decide", async (Guid id, AppealDecision request, ClaimsPrincipal user, AccountResolver accounts, IEmailSender email,
            TimeProvider clock, HttpContext context, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var (db, now) = (accounts.Db!, clock.GetUtcNow());
            var appeal = await db.Appeals.FindAsync([id], cancellationToken);
            if (appeal is null) return Results.NotFound();
            if (appeal.Status != AppealStatus.Pending) return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "This appeal has been decided.");
            if (request.Outcome is not ("uphold" or "overturn")) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Uphold or overturn.");
            var sanction = await db.Sanctions.SingleAsync(s => s.Id == appeal.SanctionId, cancellationToken);
            if (request.Outcome == "overturn" && sanction.Kind == SanctionKind.Termination && sanction.LiftedAt is null) return Problem(409, ProblemCodes.InvalidRequest, "Use the restricted account reinstatement workflow before recording a termination appeal outcome.");
            var subject = await db.MemberProfiles.FindAsync([sanction.AccountId], cancellationToken);
            var refusal = ModerationPolicy.MayDecideAppeal(sanction, current!.Account!.Id, current.StaffRole, subject?.Employee == true,
                await OwnAccountAsync(db, current.Account.Id, sanction.AccountId, cancellationToken));
            if (refusal != ModerationRefusal.None) return Refused(refusal);
            await using var outcomeCase=sanction.CaseId is{}caseId?await Retention.PreservationLease.CaseAsync(db,caseId,cancellationToken):null;
            await using var outcomeTransaction=await db.Database.BeginTransactionAsync(cancellationToken);
            (appeal.Status, appeal.DecidedBy, appeal.DecidedAt) = (request.Outcome == "overturn" ? AppealStatus.Overturned : AppealStatus.Upheld, current.Account.Id, now);
            if (appeal.Status == AppealStatus.Overturned && sanction.LiftedAt is null) (sanction.LiftedAt, sanction.LiftedBy) = (now, current.Account.Id);
            Audit.Record(db, now, current.Account.Id, "account", "appeal." + request.Outcome, "appeal", appeal.Id.ToString(), current.StaffRole.ToString());
            await db.SaveChangesAsync(cancellationToken);
            if(sanction.CaseId is{}sourceCase)await ReportOutcomeCapture.InTransactionAsync(db,sourceCase,now,cancellationToken);
            await outcomeTransaction.CommitAsync(cancellationToken);
            await outcomeTransaction.DisposeAsync();
            if(outcomeCase is not null)await outcomeCase.DisposeAsync();
            await NotifyAsync(db, email, EmailBranding.Read(key => accounts.Services.GetRequiredService<IConfiguration>()[key]), appeal.AccountId, appeal.Status == AppealStatus.Overturned ? NoticeKind.AppealOverturned : NoticeKind.AppealUpheld, sanction.Id, now, cancellationToken, Retention.ModerationLifecycleFilter.Current(context));
            return Results.Ok(new AppealView(appeal.Id, sanction.Id, Wire(appeal.Status), appeal.CreatedAt));
        });

        // D134, D146: an admin links a staff-realm account to the one member account its owner uses personally.
        admin.MapPut("/staff-links/{staffId:guid}", async (Guid staffId, StaffLinkRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var (db, now) = (accounts.Db!, clock.GetUtcNow());
            var staff = await db.Accounts.FindAsync([staffId], cancellationToken);
            if (staff is not { Realm: AccountRealm.Staff }) return Results.NotFound();
            var conflicts = accounts.Services.GetRequiredService<StaffConflictHistory>();
            var existing = await db.StaffMemberLinks.FindAsync([staffId], cancellationToken);
            if (existing is not null)
            {
                await conflicts.PreserveAsync(existing, now, cancellationToken);
                db.StaffMemberLinks.Remove(existing);
            }
            if (request.MemberAccountId is { } member)
            {
                if (await db.Accounts.FindAsync([member], cancellationToken) is not { Realm: AccountRealm.Members }) return Results.NotFound();
                var link = new StaffMemberLink { StaffAccountId = staffId, MemberAccountId = member, LinkedAt = now, LinkedBy = current!.Account!.Id };
                db.StaffMemberLinks.Add(link);
                await conflicts.PreserveAsync(link, now, cancellationToken);
            }
            Audit.Record(db, now, current!.Account!.Id, "account", request.MemberAccountId is null ? "staff-link.removed" : "staff-link.set", "account", staffId.ToString(),
                request.MemberAccountId?.ToString());
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "That member account is linked to another staff account."); }
            return Results.NoContent();
        });

        // D150: an admin lifts the 30-day wait for a genuine move or a mistake; the next home-city change may enter another market.
        admin.MapPost("/accounts/{id:guid}/home-move-override", async (Guid id, HomeMoveOverride request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > ModerationPolicy.ReasonMax)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Give a reason.");
            var (db, now) = (accounts.Db!, clock.GetUtcNow());
            var profile = await db.MemberProfiles.FindAsync([id], cancellationToken);
            if (profile is null) return Results.NotFound();
            (profile.HomeMarketMovedTo, profile.HomeMarketMovedAt) = (null, null);
            Audit.Record(db, now, current!.Account!.Id, "account", "home-market.override", "account", id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(await SummaryAsync(db, id, now, cancellationToken));
        });

        admin.MapGet("/accounts/{id:guid}/summary", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (_, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            return await accounts.Db!.Accounts.FindAsync([id], cancellationToken) is null ? Results.NotFound()
                : Results.Ok(await SummaryAsync(accounts.Db!, id, clock.GetUtcNow(), cancellationToken));
        });

        // D151: complimentary Plus for beta testers; admins grant, change, extend and revoke, all audited.
        admin.MapPost("/accounts/{id:guid}/entitlements", async (Guid id, EntitlementGrant request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var (db, now) = (accounts.Db!, clock.GetUtcNow());
            if (await db.MemberProfiles.FindAsync([id], cancellationToken) is null) return Results.NotFound();
            var starts = request.StartsAt ?? now;
            if (!Enum.TryParse<PlanTier>(request.Tier, true, out var tier) || !Enum.IsDefined(tier) || int.TryParse(request.Tier, out _)
                || !EntitlementPolicy.ValidGrant(tier, starts, request.EndsAt, request.Reason?.Trim()))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidEntitlement, "A grant needs Plus or Premium, an end within a year and a reason.");
            var grant = new Entitlement { Id = Guid.NewGuid(), AccountId = id, Tier = tier, Source = EntitlementSource.AdminGrant, StartsAt = starts, EndsAt = request.EndsAt,
                Reason = request.Reason!.Trim(), GrantedBy = current!.Account!.Id, CreatedAt = now,
                Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim()[..Math.Min(request.Note.Trim().Length, 500)] };
            db.Entitlements.Add(grant);
            Audit.Record(db, now, current.Account.Id, "account", "entitlement.granted", "account", id.ToString(), $"{tier}:{grant.Id}");
            await db.SaveChangesAsync(cancellationToken);
            return Results.Created($"/api/admin/entitlements/{grant.Id}", Entitlements.View(grant, now));
        });
        admin.MapPut("/entitlements/{id:guid}", async (Guid id, EntitlementChange request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var (db, now) = (accounts.Db!, clock.GetUtcNow());
            var grant = await db.Entitlements.FindAsync([id], cancellationToken);
            if (grant is not { Source: EntitlementSource.AdminGrant } || grant.RevokedAt is not null) return Results.NotFound();
            var tier = grant.Tier;
            if (request.Tier is not null && (!Enum.TryParse(request.Tier, true, out tier) || !Enum.IsDefined(tier) || int.TryParse(request.Tier, out _)))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidEntitlement, "Unknown tier.");
            var ends = request.EndsAt ?? grant.EndsAt;
            var reason = request.Reason?.Trim() ?? grant.Reason;
            // An extension is measured from now, so a grant can run on in yearly steps.
            if (!EntitlementPolicy.ValidGrant(tier, grant.StartsAt > now ? grant.StartsAt : now, ends, reason))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidEntitlement, "A grant needs Plus or Premium, an end within a year and a reason.");
            (grant.Tier, grant.EndsAt, grant.Reason) = (tier, ends, reason);
            Audit.Record(db, now, current!.Account!.Id, "account", "entitlement.changed", "account", grant.AccountId.ToString(), $"{tier}:{grant.Id}");
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(Entitlements.View(grant, now));
        });
        admin.MapPost("/entitlements/{id:guid}/revoke", async (Guid id, EntitlementRevoke? request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Admin, cancellationToken);
            if (denied is not null) return denied;
            var (db, now) = (accounts.Db!, clock.GetUtcNow());
            var grant = await db.Entitlements.FindAsync([id], cancellationToken);
            if (grant is not { Source: EntitlementSource.AdminGrant } || grant.RevokedAt is not null) return Results.NotFound();
            if (request?.ReasonCode is { } why && !AccountReasons.Valid(AccountReasons.RevokeComp, why))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Choose a listed reason.");
            (grant.RevokedAt, grant.RevokedBy, grant.RevokedReason) = (now, current!.Account!.Id, request?.ReasonCode);
            Audit.Record(db, now, current.Account.Id, "account", "entitlement.revoked", "account", grant.AccountId.ToString(), grant.Id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(Entitlements.View(grant, now));
        });
    }

    private static IResult Refused(ModerationRefusal refusal) => refusal switch
    {
        ModerationRefusal.TooLong => Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Support restricts for up to 30 days; Trust & Safety and Admin restrict or suspend for up to 90."),
        ModerationRefusal.ReasonRequired => Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Give a reason (up to 1,000 characters)."),
        _ => Problem(StatusCodes.Status403Forbidden, ProblemCodes.ModerationNotPermitted, refusal switch
        {
            ModerationRefusal.OwnAccount => "You can't decide a case about your own member account.",
            ModerationRefusal.StaffAffiliatedCase => "Cases about staff-affiliated accounts are for admins.",
            ModerationRefusal.AdminSanction => "A higher role applied this; only that role or above can change it.",
            _ => "Your role can't do this.",
        }),
    };

    private static async Task<bool> OwnAccountAsync(SwoovrDbContext db, Guid staff, Guid member, CancellationToken cancellationToken) =>
        staff == member || await db.StaffMemberLinks.AnyAsync(l => l.StaffAccountId == staff && l.MemberAccountId == member, cancellationToken);

    /// <summary>A case the caller's role may open: support never sees the admin queue (404, like an unknown id).</summary>
    private static async Task<(CurrentAccount? Current, ModerationCase? Case, IResult? Denied)> CaseAsync(ClaimsPrincipal user, AccountResolver accounts, Guid id,
        CancellationToken cancellationToken, bool read = false)
    {
        var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
        if (denied is not null) return (null, null, denied);
        var item = await accounts.Db!.ModerationCases.FindAsync([id], cancellationToken);
        if (item is null || item.Queue == CaseQueue.Admin && current!.StaffRole != AccountRole.Admin) return (null, null, Results.NotFound());
        if (read && await StaffAccessEndpoints.ExcludedAsync(accounts.Db,current!.Account!.Id,
            await Retention.SafetyRetention.CaseAccountsAsync(accounts.Db,id,cancellationToken),cancellationToken))
            return (null,null,StaffAccessEndpoints.Conflict());
        return (current, item, null);
    }

    /// <summary>Applies one action (D133) and notifies the member; returns a refusal, or null when done.</summary>
    private static async Task<IResult?> ActAsync(SwoovrDbContext db, IEmailSender email, EmailBranding branding, CurrentAccount current, Guid subjectId, ModerationCase? item,
        ModerationActionRequest request, DateTimeOffset now, CancellationToken cancellationToken, Retention.PreservationLease? barrier = null, RegistryPopulation? population = null, ModerationTransparencyRecorder? reporting=null, CaseSignOff? approved = null)
    {
        var action = request.Action switch
        {
            "dismiss" => ModerationAction.Dismiss, "warn" => ModerationAction.Warn, "restrict" => ModerationAction.Restrict,
            "suspend" => ModerationAction.Suspend, "terminate" => ModerationAction.Terminate, _ => (ModerationAction?)null,
        };
        if (action is null) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Unknown action.");
        if (!await db.Accounts.AnyAsync(a=>a.Id==subjectId&&a.Realm==AccountRealm.Members,cancellationToken)) return Results.NotFound();
        var subject = await db.MemberProfiles.FindAsync([subjectId], cancellationToken);
        var staffAffiliated = subject?.Employee == true || item?.Queue == CaseQueue.Admin;
        var duration = request.Days is { } days ? TimeSpan.FromDays(days) : (TimeSpan?)null;
        var refusal = ModerationPolicy.Check(action.Value, current.StaffRole, staffAffiliated, await OwnAccountAsync(db, current.Account!.Id, subjectId, cancellationToken),
            duration, request.Reason?.Trim());
        if (refusal != ModerationRefusal.None) return Refused(refusal);
        // D323: a set reason code, when given, must belong to this action; the internal note is bounded and never shown to the member.
        if (request.ReasonCode is not null && !AccountReasons.Valid(AccountReasons.ForAction(request.Action), request.ReasonCode)
            || request.Note is { Length: > ModerationPolicy.ReasonMax })
            return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Choose a listed reason; notes are up to 1,000 characters.");
        // DEFAULT: suspension and termination need a recent sign-in (D481 role window), like other sensitive admin actions.
        if (action is ModerationAction.Suspend or ModerationAction.Terminate && !current.RecentlyAuthenticated(now))
            return Problem(StatusCodes.Status403Forbidden, ProblemCodes.StaleSession, "Sign in again to do this.");
        // #88 (policy §11, §15): termination needs live time-limited access; a declared conflict of interest refuses any action.
        if (action == ModerationAction.Terminate && await StaffAccessEndpoints.GrantAsync(db, current.Account.Id, StaffAccessPolicy.Termination, now, cancellationToken) is null)
            return StaffAccessEndpoints.NeedsGrant(StaffAccessPolicy.Termination);
        if (await StaffAccessEndpoints.ExcludedAsync(db, current.Account.Id, [subjectId], cancellationToken)) return StaffAccessEndpoints.Conflict();
        // Q207 (D522): on a case about a staff member nobody decides alone: the decision is proposed, and it runs only once an
        // admin and the Trust and Safety Leader have signed it off (then `approved` is that sign-off).
        if (approved is null && CaseSignOffPolicy.Required(await AboutStaffAsync(db, subjectId, cancellationToken)))
            return item is null
                ? Problem(StatusCodes.Status409Conflict, ProblemCodes.SignOffRequired, "Decisions about a staff member go through a case and need sign-off.")
                : await ProposeAsync(db, current, item, request, now, cancellationToken);
        await using var outcomeCase=item is not null?await Retention.PreservationLease.CaseAsync(db,item.Id,cancellationToken):null;
        // RegistryPopulation may save source state: own the transaction BEFORE staging the sanction/registry changes.
        await using var outcomeTransaction=await db.Database.BeginTransactionAsync(cancellationToken);
        // D465 (PR 650 review): this marks the case Reviewed, out of the open queue, so (as for a close) a returning-member match
        // added since the case was loaded is never moved out unseen, nor acted on under the queue it had before the match.
        if (item is not null && (await ReturningMatch.AddedSinceAsync(db, item.Id, item.MatchSignals, cancellationToken)).Count > 0)
            return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "A returning-member match was just added to this case. Review it before acting.");
        Sanction? sanction = null;
        if (action != ModerationAction.Dismiss)
        {
            var kind = action switch
            {
                ModerationAction.Warn => SanctionKind.Warning, ModerationAction.Restrict => SanctionKind.Restriction,
                ModerationAction.Suspend => SanctionKind.Suspension, _ => SanctionKind.Termination,
            };
            sanction = new Sanction
            {
                Id = Guid.NewGuid(), AccountId = subjectId, CaseId = item?.Id, Kind = kind, Reason = request.Reason!.Trim(), StartsAt = now,
                EndsAt = kind is SanctionKind.Restriction or SanctionKind.Suspension ? now + duration : null,
                HideFromDiscovery = kind == SanctionKind.Restriction && request.HideFromDiscovery,
                NoNewRequests = kind == SanctionKind.Restriction && request.NoNewRequests,
                NoMessages = kind == SanctionKind.Restriction && request.NoMessages,
                NoPhotoUploads = kind == SanctionKind.Restriction && request.NoPhotoUploads,
                CreatedBy = current.Account.Id, CreatedByRole = current.StaffRole,
                ReasonCode = request.ReasonCode, InternalNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
            };
            db.Sanctions.Add(sanction);
            // D348, #278: a restriction, suspension or termination deletes the stored Near me reading at once.
            await Travel.NearMeEndpoints.ForgetAsync(db, subjectId, cancellationToken);
            if (kind == SanctionKind.Termination)
                await (population ?? throw new InvalidOperationException("Registry population is not configured.")).StageAsync(sanction,now,cancellationToken);
        }
        if(sanction?.Kind==SanctionKind.Termination)
        {
            ModerationTransparencyMetadata metadata;
            try{metadata=await ModerationTransparencyRecorder.ChoiceAsync(db,sanction.CaseId,request.Reporting,cancellationToken);}
            catch(ArgumentException){return Problem(400,ProblemCodes.InvalidRequest,"Check the reviewed reporting basis and source.");}
            await (reporting??throw new InvalidOperationException("Reporting is not configured.")).StageSanctionAsync(sanction,now,metadata,cancellationToken);
        }
        if (item is not null) (item.Status, item.UpdatedAt) = (CaseStatus.Reviewed, now);
        Audit.Record(db, now, current.Account.Id, "account", "moderation." + request.Action, item is null ? "account" : "moderation-case",
            (item?.Id ?? subjectId).ToString(), approved is null ? $"{current.StaffRole}:{sanction?.Id}" : $"{current.StaffRole}:{sanction?.Id}:sign-off:{approved.Id}");
        await db.SaveChangesAsync(cancellationToken);
        if(item is not null)await ReportOutcomeCapture.InTransactionAsync(db,item.Id,now,cancellationToken);
        await outcomeTransaction.CommitAsync(cancellationToken);
        await outcomeTransaction.DisposeAsync();
        if(outcomeCase is not null)await outcomeCase.DisposeAsync();
        if (sanction is not null)
            await NotifyAsync(db, email, branding, subjectId, sanction.Kind switch
            {
                SanctionKind.Warning => NoticeKind.Warning, SanctionKind.Restriction => NoticeKind.Restriction,
                SanctionKind.Suspension => NoticeKind.Suspension, _ => NoticeKind.Termination,
            }, sanction.Id, now, cancellationToken, barrier);
        return null;
    }

    /// <summary>Q207 (D522): records the decision as proposed (one open proposal per case); the proposer claims an unassigned case.</summary>
    private static async Task<IResult> ProposeAsync(SwoovrDbContext db, CurrentAccount current, ModerationCase item, ModerationActionRequest request, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var me = current.Account!.Id;
        await using var lease = await Retention.PreservationLease.CaseAsync(db, item.Id, cancellationToken);
        await db.Entry(item).ReloadAsync(cancellationToken);
        if (item.AssignedTo is { } owner && owner != me)
            return Problem(StatusCodes.Status409Conflict, ProblemCodes.CaseAssigned, "Another reviewer has this case. Ask them to release it first.");
        if (await db.CaseSignOffs.AnyAsync(o => o.CaseId == item.Id && o.State == CaseSignOffState.Proposed, cancellationToken))
            return Problem(StatusCodes.Status409Conflict, ProblemCodes.SignOffRequired, "A decision on this case is already waiting for sign-off.");
        var proposal = new CaseSignOff
        {
            Id = Guid.NewGuid(), CaseId = item.Id, SubjectAccountId = item.SubjectAccountId, Action = request.Action, Request = JsonSerializer.Serialize(request, SignOffJson),
            ProposedBy = me, ProposedAt = now, State = CaseSignOffState.Proposed,
        };
        db.CaseSignOffs.Add(proposal);
        if (item.AssignedTo is null) (item.AssignedTo, item.AssignedAt) = (me, now);
        item.UpdatedAt = now;
        Audit.Record(db, now, me, "account", "case.sign-off-proposed", "moderation-case", item.Id.ToString(), $"{request.Action}:{proposal.Id}");
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation, ConstraintName: "ix_case_sign_offs_one_proposed" })
        { return Problem(StatusCodes.Status409Conflict, ProblemCodes.SignOffRequired, "A decision on this case is already waiting for sign-off."); }
        return Results.Json(SignOffView(proposal), statusCode: StatusCodes.Status202Accepted);
    }

    /// <summary>Q207 (D522): the subject is staff: marked as an employee (D134) or a staff member's linked member account.</summary>
    private static async Task<bool> AboutStaffAsync(SwoovrDbContext db, Guid subject, CancellationToken cancellationToken) =>
        await db.MemberProfiles.AnyAsync(p => p.AccountId == subject && p.Employee, cancellationToken)
        || await db.StaffMemberLinks.AnyAsync(l => l.MemberAccountId == subject, cancellationToken);

    private static readonly JsonSerializerOptions SignOffJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Q207 (D522, PR 858 review): a proposal once the case content has expired. The action, days, restriction scopes and reporting
    /// choice stay (they are the approval's metadata); the reason reads like the sanction's, and the internal note is gone.
    /// </summary>
    public static string RedactedSignOffRequest(string json)
    {
        var request = JsonSerializer.Deserialize<ModerationActionRequest>(json, SignOffJson);
        if (request is null) return json;
        return JsonSerializer.Serialize(request with
        {
            Reason = request.Reason is null ? null : "Historical enforcement decision; detailed record retention ended.", Note = null,
        }, SignOffJson);
    }

    private static CaseSignOffView SignOffView(CaseSignOff o)
    {
        var request = JsonSerializer.Deserialize<ModerationActionRequest>(o.Request, SignOffJson);
        // Every decision-bearing field the approval will run, so approvers never sign off settings they can't see (PR 858 review).
        var restrict = o.Action == "restrict";
        return new(o.Id, o.Action, request?.Reason, request?.Days, o.ProposedBy, o.ProposedAt, o.AdminApprovedBy, o.LeaderApprovedBy,
            o.State switch { CaseSignOffState.Proposed => "proposed", CaseSignOffState.Approved => "approved", _ => "rejected" }, o.RejectedBy, o.DecidedAt,
            restrict && request?.HideFromDiscovery == true, restrict && request?.NoNewRequests == true, restrict && request?.NoMessages == true,
            restrict && request?.NoPhotoUploads == true, o.Action == "terminate" ? request?.Reporting : null, request?.ReasonCode, request?.Note);
    }

    /// <summary>
    /// Q207 (D522): whether any admin other than these two could approve on this case (active, staff, no conflict). The conflict
    /// scope is the whole case (subject, reporters, related accounts), the same one the approval itself checks (PR 858 review).
    /// </summary>
    public static async Task<bool> NoOtherAdminAsync(SwoovrDbContext db, Guid proposer, Guid leader, Guid caseId, Guid subject, CancellationToken cancellationToken)
    {
        var people = await Retention.SafetyRetention.CaseAccountsAsync(db, caseId, cancellationToken);
        // A root admin holds Admin without a role grant (AccountResolver), so counts too (PR 858 review).
        var admins = await db.Accounts.Where(a => a.Realm == AccountRealm.Staff && a.Status == AccountStatus.Active && a.Id != proposer && a.Id != leader && a.Id != subject
                && (a.IsRootAdmin || db.RoleGrants.Any(g => g.AccountId == a.Id && g.Role == AccountRole.Admin)))
            .Select(a => a.Id).ToListAsync(cancellationToken);
        foreach (var admin in admins)
            if (!await StaffAccessEndpoints.ExcludedAsync(db, admin, people, cancellationToken)) return false;
        return true;
    }

    private static IResult SignOffRefused(SignOffRefusal refusal) => Problem(StatusCodes.Status409Conflict, ProblemCodes.SignOffRefused, refusal switch
    {
        SignOffRefusal.NotPending => "This decision isn't waiting for sign-off any more.",
        SignOffRefusal.OwnProposal => "You proposed this decision, so someone else signs it off.",
        SignOffRefusal.AlreadyApproved => "You've already approved this decision. The other approval has to come from someone else.",
        _ => "Only an admin or the Trust and Safety Leader can sign off a decision about a staff member.",
    });

    private static SanctionView View(Sanction s, DateTimeOffset now) => new(s.Id, s.AccountId, s.CaseId, Wire(s.Kind), s.Reason, s.StartsAt, s.EndsAt,
        s.HideFromDiscovery, s.NoNewRequests, s.NoMessages, s.CreatedBy, Wire(s.CreatedByRole), s.LiftedAt, Enforcement.Live(s, now), s.ReasonCode, s.InternalNote, s.NoPhotoUploads);

    private static async Task<List<CaseSummaryView>> SummariesAsync(SwoovrDbContext db, List<ModerationCase> cases, CancellationToken cancellationToken)
    {
        var ids = cases.Select(c => c.Id).ToList();
        var subjects = cases.Select(c => c.SubjectAccountId).Distinct().ToList();
        var counts = await db.Reports.Where(r => ids.Contains(r.CaseId)).GroupBy(r => r.CaseId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        var names = await db.MemberProfiles.Where(p => subjects.Contains(p.AccountId)).ToDictionaryAsync(p => p.AccountId, p => p.DisplayName, cancellationToken);
        var waiting = (await db.CaseSignOffs.Where(o => ids.Contains(o.CaseId) && o.State == CaseSignOffState.Proposed).Select(o => o.CaseId).ToListAsync(cancellationToken)).ToHashSet();
        // Issue 840 (D537): cases with an impersonation or fake-profile report, for the queue's filter and label.
        var impersonation = ReportPolicy.ImpersonationCategories.ToList();
        var posing = (await db.Reports.Where(r => ids.Contains(r.CaseId) && impersonation.Contains(r.CategoryId)).Select(r => r.CaseId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        return cases.Select(c => new CaseSummaryView(c.Id, c.SubjectAccountId, names.GetValueOrDefault(c.SubjectAccountId), Wire(c.Status), Wire(c.Queue), Wire(c.Priority),
            counts.GetValueOrDefault(c.Id), c.CreatedAt, c.UpdatedAt, c.EscalatedAt is not null && c.AcknowledgedAt is null, c.SystemFlag, c.MatchSignals,
            waiting.Contains(c.Id), c.AssignedTo, posing.Contains(c.Id))).ToList();
    }

    /// <summary>The case page. Q206 (D521): sealed evidence is opened here, behind the case access rules the callers apply, and
    /// each opening is audited (who, which case, how many items; ids only).</summary>
    private static async Task<CaseDetailView> DetailAsync(SwoovrDbContext db, Evidence.EvidenceKeys keys, CurrentAccount current, ModerationCase item, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var reports = await db.Reports.Where(r => r.CaseId == item.Id).OrderBy(r => r.CreatedAt).ToListAsync(cancellationToken);
        var evidence = (await Evidence.ReportEvidence.OpenAsync(db, keys, db.CaseEvidence.Where(e => e.CaseId == item.Id), cancellationToken)).OrderBy(e => e.CapturedAt).ToList();
        if (evidence.Count(e => e.EvidenceItemId is not null) is > 0 and var opened)
        {
            Audit.Record(db, now, current.Account!.Id, "account", "case.evidence-opened", "moderation-case", item.Id.ToString(), $"items:{opened}");
            await db.SaveChangesAsync(cancellationToken);
        }
        var sanctions = await db.Sanctions.Where(s => s.AccountId == item.SubjectAccountId && s.CaseId == item.Id).OrderByDescending(s => s.StartsAt).ToListAsync(cancellationToken);
        var subject = await db.MemberProfiles.FindAsync([item.SubjectAccountId], cancellationToken);
        // D499 (#86): each report's images with their state now (an image is opened only through the case view, with a purpose).
        var attachments = await ReportAttachmentEndpoints.ForCaseAsync(db, reports.Select(r => r.Id).ToList(), cancellationToken);
        // Q207 (D522): the latest decision proposed on a case about staff, and whether this reader may approve or reject it now.
        var signOff = await db.CaseSignOffs.AsNoTracking().Where(o => o.CaseId == item.Id).OrderByDescending(o => o.ProposedAt).FirstOrDefaultAsync(cancellationToken);
        var me = current.Account!.Id;
        var isAdmin = current.Allows(AccountRole.Admin);
        var canApprove = signOff is not null && CaseSignOffPolicy.Approve(signOff, me, isAdmin, isAdmin && current.Account.TrustSafetyLeader,
            isAdmin && current.Account.TrustSafetyLeader && await NoOtherAdminAsync(db, signOff.ProposedBy, me, item.Id, item.SubjectAccountId, cancellationToken)).Refusal == SignOffRefusal.None;
        // PR 858 review: an admin who already approved (or can't approve) may still reject while it waits.
        var canReject = signOff is not null && CaseSignOffPolicy.Reject(signOff, me, isAdmin, isAdmin && current.Account.TrustSafetyLeader) == SignOffRefusal.None;
        return new((await SummariesAsync(db, [item], cancellationToken))[0], subject?.Employee == true,
            reports.Select(r => new CaseReportView(r.Id, r.ReporterAccountId, Wire(r.SubjectType), r.SubjectRef, r.CategoryId, Wire(r.Priority), r.Text, r.CreatedAt, r.Police, r.SupportReference,
                attachments.TryGetValue(r.Id, out var images) ? images : [])).ToList(),
            evidence.Select(e => new CaseEvidenceView(e.ReportId, e.Kind, e.Snapshot ?? "", e.CapturedAt)).ToList(),
            sanctions.Select(s => View(s, now)).ToList(), item.EvidencePurgedAt,
            CaseSignOffPolicy.Required(await AboutStaffAsync(db, item.SubjectAccountId, cancellationToken)), signOff is null ? null : SignOffView(signOff), canApprove, canReject);
    }

    public static async Task<AccountAdminSummary> SummaryAsync(SwoovrDbContext db, Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var account = await db.Accounts.SingleAsync(a => a.Id == id, cancellationToken);
        var profile = await db.MemberProfiles.FindAsync([id], cancellationToken);
        var sanctions = await db.Sanctions.Where(s => s.AccountId == id).OrderByDescending(s => s.StartsAt).ToListAsync(cancellationToken);
        var grants = await db.Entitlements.Where(e => e.AccountId == id).OrderByDescending(e => e.CreatedAt).ToListAsync(cancellationToken);
        var plan = profile is null ? PlanTier.Free : EntitlementPolicy.Effective(grants, FoundingPlus.Active(profile, now), now);
        return new(id, Wire(account.Realm), Wire(account.Status), profile?.DisplayName, profile is null ? null : Wire(profile.AgeStatus),
            profile is null ? null : Wire(profile.IdStatus), profile?.CanRequestIdVerification ?? false, profile?.Bot ?? false, profile?.Employee ?? false,
            profile?.FoundingMember ?? false, profile?.HomeMarketId, profile?.HomeMarketMovedAt, Wire(plan), sanctions.Select(s => View(s, now)).ToList(),
            grants.Select(g => Entitlements.View(g, now)).ToList(),
            await db.ModerationCases.CountAsync(c => c.SubjectAccountId == id && (c.Status == CaseStatus.Open || c.Status == CaseStatus.UnderReview), cancellationToken),
            profile?.DateOfBirthVerified ?? false,
            // D349: the scheduled Home City check, counts only, never where.
            account.Realm == AccountRealm.Members ? await Travel.HomeCityCheckJob.ViewAsync(db, profile, cancellationToken) : null,
            profile is null ? "none" : Wire(profile.DobCheck),
            // D191: only that a verified identity is on file, when and from which country; never the fields.
            await db.VerifiedIdentities.Where(i => i.AccountId == id).Select(i => (DateTimeOffset?)i.VerifiedAt).SingleOrDefaultAsync(cancellationToken),
            await db.VerifiedIdentities.Where(i => i.AccountId == id).Select(i => i.IssuingCountry).SingleOrDefaultAsync(cancellationToken),
            profile?.DateOfBirth is{}date?AgePolicy.YearsOn(date,DateOnly.FromDateTime(now.UtcDateTime)):null,
            FoundingPlusEndsAt: profile is null ? null : FoundingPlus.ShownEnd(profile, now));
    }
}

/// <summary>
/// The entitlement service (D151): every feature asks this for the member's effective tier, never a payment
/// provider. Admin grants, later promotions and paid plans are rows in `entitlements`; founding membership is read from
/// the profile.
/// </summary>
public static class Entitlements
{
    public static async Task<PlanTier> TierAsync(SwoovrDbContext db, MemberProfile profile, DateTimeOffset now, CancellationToken cancellationToken) =>
        EntitlementPolicy.Effective(await db.Entitlements.Where(e => e.AccountId == profile.AccountId && e.RevokedAt == null).ToListAsync(cancellationToken),
            FoundingPlus.Active(profile, now), now);

    public static async Task<PlanView> PlanAsync(SwoovrDbContext db, MemberProfile profile, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var valid = (await db.Entitlements.Where(e => e.AccountId == profile.AccountId && e.RevokedAt == null).ToListAsync(cancellationToken))
            .Where(e => EntitlementPolicy.Valid(e, now)).OrderByDescending(e => e.Tier).ThenByDescending(e => e.EndsAt).FirstOrDefault();
        var tier = await TierAsync(db, profile, now, cancellationToken);
        if (tier == PlanTier.Free) return new("free", null, null, false);
        // D562: when a Plus grant and founding Plus overlap, show whichever lasts longer.
        var founding = FoundingPlus.Active(profile, now);
        var foundingEnd = FoundingPlus.ShownEnd(profile, now);
        var foundingLonger = founding && tier == PlanTier.Plus && valid?.EndsAt is { } grantEnd && (foundingEnd is null || foundingEnd > grantEnd);
        // D572: a paid plan that renews has no end to show; its stored end includes the days of grace (D571).
        if (valid is { Source: EntitlementSource.Paid } && valid.Tier == tier && !foundingLonger
            && await db.BillingSubscriptions.AnyAsync(s => s.Id == valid.BillingSubscriptionId && s.Renews && s.State != BillingState.Ended, cancellationToken))
            return new(AccountEndpoints.Wire(tier), AccountEndpoints.Wire(valid.Source), null, false);
        if (valid is not null && valid.Tier == tier && !foundingLonger)
            return new(AccountEndpoints.Wire(tier), AccountEndpoints.Wire(valid.Source), valid.EndsAt, valid.Source == EntitlementSource.AdminGrant);
        return new(AccountEndpoints.Wire(tier), "founding", foundingEnd, true);
    }

    public static EntitlementView View(Entitlement e, DateTimeOffset now) => new(e.Id, AccountEndpoints.Wire(e.Tier), AccountEndpoints.Wire(e.Source), e.StartsAt, e.EndsAt,
        e.Reason, e.GrantedBy, e.CreatedAt, e.RevokedAt, EntitlementPolicy.Valid(e, now), e.Note, e.RevokedReason);
}
