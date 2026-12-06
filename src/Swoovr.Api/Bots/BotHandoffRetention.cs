using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Evidence;
using Swoovr.Api.Retention;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Bots;

/// <summary>
/// D510/D511 (Q214 A until answered): a handed-off question's text is erased 90 days after the handoff is resolved or
/// cancelled. The row stays with ids and times only, for counts. A member or bot under a legal hold, or named by evidence, keeps
/// the text until the hold ends. Fails closed (returns false) when hold status can't be read.
/// D527 (#860): the request's thread (follow-ups and team replies) goes with its question, in the same transaction. The sweep
/// runs every time, so a thread an interrupted run left behind an erased question goes on the next run.
/// D556 (#893): photos in the thread are marked removed in the same transaction; the media sweep deletes their objects.
/// </summary>
public sealed class BotHandoffRetention(SwoovrDbContext db, EvidencePreservation evidence)
{
    public async Task<bool> EraseAsync(DateTimeOffset now, CancellationToken token)
    {
        // D511: daily bot counts (no member, no text) go after 13 months.
        var oldest = DateOnly.FromDateTime((now - BotMetrics.Retention).UtcDateTime);
        await db.BotInsightDays.Where(d => d.Day < oldest).ExecuteDeleteAsync(token);
        var cutoff = now - BotHandoffPolicy.QuestionRetention;
        await using var lease = await PreservationLease.ExclusiveAsync(db, token);
        // PR 812 review: erasing questions and removing their draft copies commit together; the sweep also runs every time, so a
        // copy an interrupted run missed is removed on the next one.
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var due = db.BotHandoffs.Where(h => h.Question != null && (h.Status == BotHandoffStatus.Resolved || h.Status == BotHandoffStatus.Cancelled) && h.ClosedAt < cutoff);
        if (await due.AnyAsync(token))
        {
            var held = await evidence.TryHeldAccountsAsync(token);
            if (held is null) return false;
            if (await db.LegalHolds.AnyAsync(h => h.RelatedAccountIds == null || h.RetentionCaseIds == null, token)) return false;
            foreach (var related in await db.LegalHolds.Where(h => h.Status != LegalHoldStatus.Released).Select(h => h.RelatedAccountIds!).ToListAsync(token)) held.UnionWith(related);
            await due.Where(h => !held.Contains(h.MemberAccountId) && !held.Contains(h.BotAccountId))
                .ExecuteUpdateAsync(u => u.SetProperty(h => h.Question, (string?)null).SetProperty(h => h.QuestionErasedAt, now), token);
        }
        // D556 (#893): a member's photo in an erased request's thread is removed with it (a blocked one stays on its known-content
        // route); the media sweep then deletes the object unless a hold names it. PR 926 review: one still pending is left to its
        // screening, which removes it once no thread names it.
        await db.MediaItems.Where(i => i.Purpose == HandoffPhotoPolicy.Purpose && i.RemovedAt == null && (i.Status == MediaStatus.Passed || i.Status == MediaStatus.Uncertain)
                && db.BotHandoffMessages.Any(m => m.MediaId == i.Id && db.BotHandoffs.Any(h => h.Id == m.HandoffId && h.QuestionErasedAt != null)))
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, now), token);
        await db.BotHandoffMessages.Where(m => db.BotHandoffs.Any(h => h.Id == m.HandoffId && h.QuestionErasedAt != null)).ExecuteDeleteAsync(token);
        await BotDraftScrub.SweepAsync(db, token);
        await transaction.CommitAsync(token);
        return true;
    }
}
