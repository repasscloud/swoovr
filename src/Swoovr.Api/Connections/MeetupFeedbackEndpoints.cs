using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;
using static Swoovr.Api.Accounts.AdminEndpoints;

namespace Swoovr.Api.Connections;

/// <summary>
/// Issue 839 (D543): private post-meet-up safety feedback.
///
/// Members (only while <c>Meetups:Feedback:Enabled</c> is on; HostingPolicy keeps it off outside local and UAT until the
/// Privacy Notice revision that describes it is in force):
/// - <c>GET /api/me/meetup-feedback</c>: the accepted meet-ups whose "How did it go?" question is open for the member
///   (<see cref="MeetupFeedbackPolicy.Open"/>), in chats they still list (never across a block), not yet answered or dismissed.
/// - <c>POST /api/me/meetups/{id}/feedback</c>: one answer per member per meet-up. The first answer stands; repeating it is a
///   no-op (the stored answer is returned). "report" is accepted only once the member has sent a report about the other member since the question opened
///   (the ordinary report flow, pre-linked to the meet-up card and their session). The other member is never told, nothing
///   they can see changes, and no score, rank or sanction follows.
///
/// Staff (Support or Admin; Trust &amp; Safety counts as Support), whatever the switch says, so answers already given can be read:
/// - the list of "something felt off" answers carries no note; reading one is a sensitive view (StaffAccessPolicy.Classify) that
///   needs a recent sign-in; marking it looked at needs one too. Conflict-of-interest exclusions apply to both members.
/// - counts (last 30 days) are aggregate only.
/// </summary>
public static class MeetupFeedbackEndpoints
{
    public const int ListLimit = 200;

    public static bool Enabled(IConfiguration configuration) => configuration.GetValue<bool>(MeetupFeedbackPolicy.Switch);

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapGet("/me/meetup-feedback", PromptsAsync);
        api.MapPost("/me/meetups/{id:guid}/feedback", AnswerAsync);
        var admin = app.MapGroup("/api/admin").RequireAuthorization();
        admin.MapGet("/meetup-feedback", ListAsync);
        admin.MapGet("/meetup-feedback/counts", CountsAsync);
        admin.MapGet("/meetup-feedback/{id:guid}", ReadAsync);
        admin.MapPost("/meetup-feedback/{id:guid}/review", ReviewAsync);
    }

    /// <summary>The member's meet-ups (of <paramref name="candidates"/>) whose question is open for them now. PR 914 review
    /// round 3: none while the feature is switched off (<paramref name="enabled"/>, <see cref="Enabled"/>), so the notification
    /// centre and every push (first send or retry) follow the switch, not just the sweep.</summary>
    public static async Task<HashSet<Guid>> OpenForAsync(SwoovrDbContext db, Guid me, IReadOnlyCollection<Guid>? candidates, DateTimeOffset now, bool enabled, CancellationToken token) =>
        enabled ? (await OpenAsync(db, me, candidates, now, token)).Select(r => r.Meetup.Id).ToHashSet() : [];

    private sealed record Candidate(Meetup Meetup, Guid? Session);

    private static async Task<List<Candidate>> OpenAsync(SwoovrDbContext db, Guid me, IReadOnlyCollection<Guid>? candidates, DateTimeOffset now, CancellationToken token)
    {
        // The longest a meet-up runs (4 hours) plus the delay and the window bounds the search.
        var earliest = now - MeetupFeedbackPolicy.Window - MeetupFeedbackPolicy.Delay - TimeSpan.FromMinutes(MeetupPolicy.Durations.Max());
        var query = from m in db.Meetups.AsNoTracking()
                    join c in MessagingEndpoints.Listed(db, me) on m.ConversationId equals c.Id
                    where (m.ProposerAccountId == me || m.RecipientAccountId == me) && m.StartsAt >= earliest && m.StartsAt < now
                        && m.AcceptedAt != null && (m.Status == MeetupStatus.Accepted || m.Status == MeetupStatus.Cancelled && m.AnsweredAt >= m.StartsAt)
                        && !db.MeetupFeedback.Any(f => f.MeetupId == m.Id && f.AccountId == me)
                    select m;
        if (candidates is not null) query = query.Where(m => candidates.Contains(m.Id));
        // PR 914 review: every filter runs before the cap. The time window bounds one member's rows, so nothing not yet due
        // or held back by a session can crowd out an open question.
        var meetups = (await query.OrderByDescending(m => m.StartsAt).ToListAsync(token)).Where(m => MeetupFeedbackPolicy.Open(m, now)).ToList();
        if (meetups.Count == 0) return [];
        var ids = meetups.Select(m => m.Id).ToList();
        var sessions = await db.MeetingSafetySessions.AsNoTracking().Where(s => s.MemberId == me && s.MeetupId != null && ids.Contains(s.MeetupId.Value))
            .OrderByDescending(s => s.CreatedAt).ToListAsync(token);
        var sessionIds = sessions.Select(s => s.Id).ToList();
        var incidents = sessionIds.Count == 0 ? [] : (await db.MeetingSafetyEvents.AsNoTracking()
            .Where(e => sessionIds.Contains(e.SessionId) && MeetupFeedbackPolicy.IncidentEvents.Contains(e.Kind)).Select(e => e.SessionId).Distinct().ToListAsync(token)).ToHashSet();
        // PR 914 review round 3: every session the member started from the meet-up must allow it (an older one still running
        // holds it back too); the newest is the one a report links to.
        return meetups.Select(m => (Meetup: m, Linked: sessions.Where(s => s.MeetupId == m.Id).ToList()))
            .Where(p => MeetupFeedbackPolicy.SessionsAllow(p.Linked, incidents.Contains))
            .Select(p => new Candidate(p.Meetup, p.Linked.FirstOrDefault()?.Id)).Take(50).ToList();
    }

    private static async Task<IResult> PromptsAsync(ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await MemberAsync(user, accounts, token);
        if (denied is not null) return denied;
        if (!Enabled(configuration)) return Results.Ok(Array.Empty<MeetupFeedbackPrompt>());
        var (db, me) = (accounts.Db!, current!.Account!.Id);
        var open = await OpenAsync(db, me, null, clock.GetUtcNow(), token);
        var others = open.Select(r => r.Meetup.ProposerAccountId == me ? r.Meetup.RecipientAccountId : r.Meetup.ProposerAccountId).Distinct().ToList();
        var names = await db.MemberProfiles.AsNoTracking().Where(p => others.Contains(p.AccountId)).ToDictionaryAsync(p => p.AccountId, p => p.DisplayName, token);
        var aliases = await db.MemberModes.AsNoTracking().Where(m => others.Contains(m.AccountId)).Select(m => new { m.AccountId, m.ModeId, m.DisplayName }).ToListAsync(token);
        return Results.Ok(open.Select(r =>
        {
            var m = r.Meetup;
            var other = m.ProposerAccountId == me ? m.RecipientAccountId : m.ProposerAccountId;
            var name = ModePrivacy.DisplayName(aliases.FirstOrDefault(a => a.AccountId == other && a.ModeId == m.ModeId)?.DisplayName, names.GetValueOrDefault(other)) ?? "Deleted member";
            return new MeetupFeedbackPrompt(m.Id, m.ConversationId, m.MessageId, r.Session, MeetupPolicy.Label(m.ModeId, m.Category) ?? "Meet-up", name, m.StartsAt);
        }).ToList());
    }

    private static async Task<IResult> AnswerAsync(Guid id, MeetupFeedbackAnswer request, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration,
        TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await MemberAsync(user, accounts, token);
        if (denied is not null) return denied;
        if (!Enabled(configuration)) return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That isn't available.");
        if (MeetupFeedbackPolicy.Parse(request.Choice) is not { } choice || !MeetupFeedbackPolicy.ValidNote(choice, request.Note))
            return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidMeetupFeedback, $"Choose an answer, and keep the note to {MeetupFeedbackPolicy.NoteMax} characters.");
        var (db, me) = (accounts.Db!, current!.Account!.Id);
        await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, me, token);
        if (!await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == me && a.Status == AccountStatus.Active, token)) return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That isn't available.");
        var now = clock.GetUtcNow();
        // The first answer stands: repeating it (or a second tab) changes nothing.
        if (await db.MeetupFeedback.AsNoTracking().Where(f => f.MeetupId == id && f.AccountId == me).Select(f => (MeetupFeedbackChoice?)f.Choice).SingleOrDefaultAsync(token) is { } given)
            return Results.Ok(new MeetupFeedbackAnswer(MeetupFeedbackPolicy.Wire(given)));
        var open = (await OpenAsync(db, me, [id], now, token)).SingleOrDefault();
        // A report sent with "Also block them" closes the chat (so it is no longer listed); the question it answered still closes.
        if (open is null && choice == MeetupFeedbackChoice.Report
            && await db.Meetups.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id && (m.ProposerAccountId == me || m.RecipientAccountId == me), token) is { } reported
            && MeetupFeedbackPolicy.Open(reported, now))
            open = new(reported, await db.MeetingSafetySessions.AsNoTracking().Where(s => s.MemberId == me && s.MeetupId == id).OrderByDescending(s => s.CreatedAt).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(token));
        if (open is null) return Problem(StatusCodes.Status409Conflict, ProblemCodes.MeetupNotOpen, "This question has closed.");
        var meetup = open.Meetup;
        var other = meetup.ProposerAccountId == me ? meetup.RecipientAccountId : meetup.ProposerAccountId;
        // "I want to report something" is recorded only after the report itself was sent (the report is the actionable part).
        if (choice == MeetupFeedbackChoice.Report
            && !await db.Reports.AnyAsync(r => r.ReporterAccountId == me && r.SubjectAccountId == other && r.CreatedAt >= MeetupFeedbackPolicy.DueAt(meetup), token))
            return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidMeetupFeedback, "Send the report first.");
        db.MeetupFeedback.Add(new MeetupFeedback
        {
            Id = Guid.NewGuid(), MeetupId = meetup.Id, AccountId = me, AboutAccountId = other, ConversationId = meetup.ConversationId, ModeId = meetup.ModeId,
            Choice = choice, Note = MeetupFeedbackPolicy.KeptNote(choice, request.Note), CreatedAt = now,
        });
        // No session started from this meet-up asks again (PR 914 review round 3: all of them, not only the newest), even if the
        // switch is later turned off.
        await db.MeetingSafetySessions.Where(s => s.MemberId == me && s.MeetupId == meetup.Id && s.AfterPromptDismissedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.AfterPromptDismissedAt, now), token);
        var asked = db.Notifications.Where(n => n.AccountId == me && n.DedupeKey == MeetupFeedbackPolicy.Dedupe(meetup.Id));
        await asked.Where(n => n.ReadAt == null).ExecuteUpdateAsync(u => u.SetProperty(n => n.ReadAt, now), token);
        await Notifications.Notifier.SuppressPendingAsync(db, asked, token); // PR 914 review: no push retry after the answer
        // The audit names the action only, never the answer or the note.
        Audit.Record(db, now, me, "account", "meetup.feedback", "meetup", meetup.Id.ToString());
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException) { return Results.Ok(new MeetupFeedbackAnswer(MeetupFeedbackPolicy.Wire(choice))); } // a concurrent first answer won
        return Results.Ok(new MeetupFeedbackAnswer(MeetupFeedbackPolicy.Wire(choice)));
    }

    private static async Task<IResult> ListAsync(string? status, ClaimsPrincipal user, AccountResolver accounts, CancellationToken token)
    {
        var (current, denied) = await StaffAsync(user, accounts, AccountRole.Support, token);
        if (denied is not null) return denied;
        var (db, me) = (accounts.Db!, current!.Account!.Id);
        var excluded = StaffAccessEndpoints.ExcludedSubjects(db, me);
        var rows = db.MeetupFeedback.AsNoTracking().Where(f => f.Choice == MeetupFeedbackChoice.Off && !excluded.Contains(f.AccountId) && !excluded.Contains(f.AboutAccountId));
        var page = status == "reviewed"
            ? await rows.Where(f => f.ReviewedAt != null).OrderByDescending(f => f.ReviewedAt).Take(ListLimit).ToListAsync(token)
            : await rows.Where(f => f.ReviewedAt == null).OrderBy(f => f.CreatedAt).Take(ListLimit).ToListAsync(token);
        return Results.Ok(await SummariesAsync(db, page, token));
    }

    /// <summary>Waiting "something felt off" answers this staff member may see, for the navigation count. A count only.</summary>
    public static Task<int> WaitingAsync(SwoovrDbContext db, Guid staff, CancellationToken token)
    {
        var excluded = StaffAccessEndpoints.ExcludedSubjects(db, staff);
        return db.MeetupFeedback.CountAsync(f => f.Choice == MeetupFeedbackChoice.Off && f.ReviewedAt == null && !excluded.Contains(f.AccountId) && !excluded.Contains(f.AboutAccountId), token);
    }

    private static async Task<IResult> CountsAsync(ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await StaffAsync(user, accounts, AccountRole.Support, token);
        if (denied is not null) return denied;
        var db = accounts.Db!;
        var since = clock.GetUtcNow().AddDays(-30);
        var counts = await db.MeetupFeedback.AsNoTracking().Where(f => f.CreatedAt >= since).GroupBy(f => f.Choice).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(token);
        int Of(MeetupFeedbackChoice c) => counts.FirstOrDefault(x => x.Key == c)?.Count ?? 0;
        return Results.Ok(new MeetupFeedbackCounts(Of(MeetupFeedbackChoice.Safe), Of(MeetupFeedbackChoice.Off), Of(MeetupFeedbackChoice.Report), Of(MeetupFeedbackChoice.Dismissed),
            await WaitingAsync(db, current!.Account!.Id, token)));
    }

    private static async Task<IResult> ReadAsync(Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await GateAsync(user, accounts, clock, token);
        if (denied is not null) return denied;
        var (db, me) = (accounts.Db!, current!.Account!.Id);
        var feedback = await db.MeetupFeedback.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id && f.Choice == MeetupFeedbackChoice.Off, token);
        if (feedback is null || await StaffAccessEndpoints.ExcludedAsync(db, me, [feedback.AccountId, feedback.AboutAccountId], token)) return NotFound();
        var summary = (await SummariesAsync(db, [feedback], token))[0];
        var meetup = feedback.MeetupId is { } plan ? await db.Meetups.AsNoTracking().SingleOrDefaultAsync(m => m.Id == plan, token) : null;
        return Results.Ok(new MeetupFeedbackDetail(summary, feedback.Note, meetup is null ? null : MeetupPolicy.Label(meetup.ModeId, meetup.Category),
            meetup is null ? null : MessagingEndpoints.VisibleVenue(meetup), meetup?.StartsAt, meetup?.DurationMinutes, feedback.ConversationId));
    }

    private static async Task<IResult> ReviewAsync(Guid id, MeetupFeedbackReview request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await GateAsync(user, accounts, clock, token);
        if (denied is not null) return denied;
        if (!MeetupFeedbackPolicy.ReviewOutcomes.Contains(request.Outcome))
            return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidMeetupFeedback, "Choose what happened.");
        var (db, me, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
        var feedback = await db.MeetupFeedback.SingleOrDefaultAsync(f => f.Id == id && f.Choice == MeetupFeedbackChoice.Off, token);
        if (feedback is null || await StaffAccessEndpoints.ExcludedAsync(db, me, [feedback.AccountId, feedback.AboutAccountId], token)) return NotFound();
        if (feedback.ReviewedAt is not null) return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidMeetupFeedback, "Someone already looked at this.");
        (feedback.ReviewedAt, feedback.ReviewedBy, feedback.ReviewOutcome) = (now, me, request.Outcome);
        Audit.Record(db, now, me, "staff", "meetup-feedback.reviewed", "meetup-feedback", feedback.Id.ToString(), request.Outcome);
        await db.SaveChangesAsync(token);
        return Results.Ok((await SummariesAsync(db, [feedback], token))[0]);
    }

    private static async Task<(CurrentAccount? Current, IResult? Denied)> GateAsync(ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await StaffAsync(user, accounts, AccountRole.Support, token);
        if (denied is not null) return (null, denied);
        if (!current!.RecentlyAuthenticated(clock.GetUtcNow())) return (null, Problem(StatusCodes.Status403Forbidden, ProblemCodes.StaleSession, "Sign in again to do this."));
        return (current, null);
    }

    private static IResult NotFound() => Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That isn't available.");

    private static async Task<List<MeetupFeedbackSummary>> SummariesAsync(SwoovrDbContext db, IReadOnlyList<MeetupFeedback> page, CancellationToken token)
    {
        var people = page.SelectMany(f => new[] { f.AccountId, f.AboutAccountId }).Distinct().ToList();
        var names = await db.MemberProfiles.AsNoTracking().Where(p => people.Contains(p.AccountId)).ToDictionaryAsync(p => p.AccountId, p => p.DisplayName, token);
        var staffIds = page.Where(f => f.ReviewedBy is not null).Select(f => f.ReviewedBy!.Value).Distinct().ToList();
        var staff = await db.Accounts.AsNoTracking().Where(a => staffIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.RegisteredFirstName is { Length: > 0 } first ? first + (a.RegisteredLastName is { Length: > 0 } last ? " " + last[..1] + "." : "") : "Staff", token);
        return page.Select(f => new MeetupFeedbackSummary(f.Id, f.CreatedAt, f.AccountId, names.GetValueOrDefault(f.AccountId), f.AboutAccountId, names.GetValueOrDefault(f.AboutAccountId),
            f.ModeId.Length == 0 ? null : f.ModeId, f.Note is { Length: > 0 }, f.ReviewedAt, f.ReviewedBy is { } by ? staff.GetValueOrDefault(by) : null, f.ReviewOutcome)).ToList();
    }
}
