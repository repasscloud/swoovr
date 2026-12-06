using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Media;

namespace Swoovr.Api.Media;

public sealed record MediaRecoveryRun(int Completed, int Waiting, int ReviewRequired);

public sealed partial class MediaPipeline
{
    private sealed class PreservationPause : Exception;
    private sealed class PreservationReview(string code) : InvalidOperationException { public string Code { get; } = code; }

    private void PausePreservation(string stage)
    {
        if (services.GetRequiredService<IHostEnvironment>().IsDevelopment()
            && services.GetRequiredService<IConfiguration>()["Media:Preservation:Fault"] == stage) throw new PreservationPause();
    }

    /// <summary>
    /// Recover committed refusal/work without ever asking the screener to inspect blocked/sealed bytes. The case and hold are
    /// about the uploader, except for a report image (D518, Q213): its uploader is the reporter, who may be the victim, so the
    /// case and hold are about the member the report names, with the reporter recorded as the source; until a report names it,
    /// it is only sealed, and one no report can name any more is escalated with ids only. Nothing is ever placed on the reporter.
    /// </summary>
    public async Task RecoverBlockedAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var initial = await db.MediaItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken);
        if (initial is not { Status: MediaStatus.Blocked } || initial.PreservationCompletedAt is not null) return;
        await using var lease = await AccountLifecycleLease.AcquireMediaAsync(db, initial.AccountId, cancellationToken);
        {
            await using var coverage = await Retention.PreservationLease.ExclusiveAsync(db, cancellationToken);
            var item = await db.MediaItems.SingleOrDefaultAsync(i => i.Id == id, cancellationToken);
            if (item is null) return;
            await db.Entry(item).ReloadAsync(cancellationToken);
            if (item.Status != MediaStatus.Blocked || item.PreservationCompletedAt is not null) return;
            item.PreservationLegacy ??= true;
            item.PreservationPendingAt ??= now;
            item.PreservationAttempts = (item.PreservationAttempts ?? 0) + 1;
            item.NextPreservationAt = MediaRecoveryPolicy.NextAttempt(item.PreservationAttempts.Value, now);
            item.PreservationError = null;
            await db.SaveChangesAsync(cancellationToken);
            Report? source = null;
            if (item.Purpose == ReportEvidencePolicy.Purpose)
            {
                source = await (from a in db.ReportAttachments.AsNoTracking() where a.MediaId == item.Id
                                join r in db.Reports.AsNoTracking() on a.ReportId equals r.Id select r).SingleOrDefaultAsync(cancellationToken);
                if (source is null) { await UnlinkedReportImageAsync(item, coverage, now, cancellationToken); return; }
            }
            // Whom the case and hold are about: the uploader, or for a report image the member the report names (never the reporter).
            var target = source?.SubjectAccountId ?? item.AccountId;
            // D556 (#893, owner 6 December 2026): a photo a member sent to the Swoovr team in a bot request stays on the sender (the
            // uploader) as a Serious Safety Incident; the case and hold say it came from a bot request, and staff get no view of it.
            Guid? botRequest = item.Purpose == HandoffPhotoPolicy.Purpose
                ? await db.BotHandoffMessages.AsNoTracking().Where(m => m.MediaId == item.Id).Select(m => (Guid?)m.HandoffId).SingleOrDefaultAsync(cancellationToken)
                : null;
            try
            {
                PausePreservation("blocked-save");
                var @case = item.CaseId is { } caseId ? await db.ModerationCases.FindAsync([caseId], cancellationToken) : null;
                if (@case is null)
                {
                    @case = await db.ModerationCases.SingleOrDefaultAsync(c => c.SubjectAccountId == target
                        && (c.Status == CaseStatus.Open || c.Status == CaseStatus.UnderReview), cancellationToken);
                    if (@case is null) db.ModerationCases.Add(@case = new ModerationCase
                    {
                        Id = Guid.NewGuid(), SubjectAccountId = target, Status = CaseStatus.Open, CreatedAt = now, SystemFlag = "media-known-content",
                    });
                    (@case.Queue, @case.Priority, @case.UpdatedAt) = (CaseQueue.Admin, ReportPriority.Urgent, now);
                    (@case.EscalatedAt, @case.AcknowledgedAt, @case.AcknowledgedBy) = (null, null, null);
                    item.CaseId = @case.Id;
                    // D518: the reporter is recorded as the source of a report image, with ids only (the report names them both).
                    if (source is not null)
                        Audit.Record(db, now, null, "system", "media.known-content-source", "moderation-case", @case.Id.ToString(),
                            $"media:{item.Id:N};report:{source.Id:N};reporter:{source.ReporterAccountId:N}");
                    // D556: the bot request it was sent in (ids only; the request may not be bound if the send was refused).
                    if (item.Purpose == HandoffPhotoPolicy.Purpose)
                        Audit.Record(db, now, null, "system", "media.known-content-source", "moderation-case", @case.Id.ToString(),
                            botRequest is { } request ? $"media:{item.Id:N};bot-handoff:{request:N}" : $"media:{item.Id:N};bot-handoff:unbound");
                    await db.SaveChangesAsync(cancellationToken);
                }
                var captured = false;
                var needsReview = false;
                var step = "hold-unavailable";
                try
                {
                    var evidence = services.GetRequiredService<Evidence.EvidencePreservation>();
                    var hold = item.HoldId is { } holdId ? await db.LegalHolds.FindAsync([holdId], cancellationToken) : null;
                    if (hold is null)
                    {
                        // Exact incident provenance includes Released: never resurrect an original released hold.
                        hold = await db.LegalHolds.SingleOrDefaultAsync(h => h.SourceMediaId == item.Id, cancellationToken);
                        if (hold is null && item.PreservationLegacy == true)
                        {
                            // Old BlockAsync used the identical timestamp for the block and its new hold.
                            // Do not adopt an unrelated earlier hold merely because its case/account matches.
                            var legacy = await db.LegalHolds.Where(h => h.SourceMediaId == null && h.CaseId == @case.Id && h.Source == "media-screening" && (h.PlacedAt == item.ScreenedAt || h.PlacedAt == item.ReviewedAt)
                                && db.LegalHoldScopes.Any(s => s.HoldId == h.Id && s.Kind == HoldScopeKind.Account && s.TargetId == target))
                                .Take(2).ToListAsync(cancellationToken);
                            if (legacy.Count > 1) throw new PreservationReview("hold-origin-ambiguous");
                            hold = legacy.SingleOrDefault();
                            if (hold is null && await db.LegalHolds.AnyAsync(h => h.CaseId == @case.Id && h.Source == "media-screening", cancellationToken))
                                throw new PreservationReview("hold-origin-unresolved");
                            if (hold is not null) { hold.SourceMediaId = item.Id; await db.SaveChangesAsync(cancellationToken); }
                        }
                        if (hold is null)
                        {
                            hold = await Evidence.LegalHoldEndpoints.PlaceAsync(db, evidence, AccountRole.Unknown, null,
                                source is not null ? $"Known-content match on an image attached to a report, case {@case.Id}"
                                    : item.Purpose == HandoffPhotoPolicy.Purpose ? $"Known-content match on a photo sent to the Swoovr team in a bot request, case {@case.Id}"
                                    : $"Known-content match on an uploaded photo, case {@case.Id}",
                                [target], [], null, null, null,
                                "Release only after legal review of the reporting and preservation obligations.", @case.Id, "media-screening", now, cancellationToken, deferCapture: true, sourceMediaId: item.Id);
                            PausePreservation("hold-create");
                        }
                        item.HoldId = hold.Id;
                        await db.SaveChangesAsync(cancellationToken);
                    }
                    if (hold.CaseId != @case.Id || hold.SourceMediaId is { } origin && origin != item.Id
                        || !await db.LegalHoldScopes.AnyAsync(s => s.HoldId == hold.Id && s.Kind == HoldScopeKind.Account && s.TargetId == target, cancellationToken))
                        throw new PreservationReview("hold-scope-mismatch");
                    if (hold.Status == LegalHoldStatus.Released)
                    {
                        needsReview = true;
                        item.PreservationError = "hold-released"; // An old recovery must never recreate a legally released hold.
                    }
                    else
                    {
                        await coverage.DisposeAsync(); // Valid hold/case links commit before object and capture work; never upgrade a shared barrier.
                        step = "seal-unavailable";
                        await SealBlockedAsync(item, cancellationToken);
                        await db.SaveChangesAsync(cancellationToken);
                        PausePreservation("object-sealed");
                        step = "capture-unavailable";
                        if (services.GetRequiredService<IHostEnvironment>().IsDevelopment()
                            && services.GetRequiredService<IConfiguration>()["Media:Preservation:Fault"] == "capture-error") throw new InvalidOperationException("development-capture-failure");
                        await evidence.CaptureAsync(hold, null, now, cancellationToken);
                        await db.SaveChangesAsync(cancellationToken);
                        captured = await db.EvidenceItems.AnyAsync(e => e.HoldId == hold.Id && e.Kind == "media-item" && e.RecordId == item.Id.ToString(), cancellationToken);
                        if (!captured) item.PreservationError = "capture-unavailable";
                        PausePreservation("capture-complete");
                    }
                }
                catch (PreservationPause) { throw; }
                catch (PreservationReview review) { item.PreservationError = review.Code; needsReview = true; }
                catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException or CryptographicException or FormatException or DbUpdateException)
                {
                    // Only machine stage/type and ids; object bytes/provider bodies never enter logs.
                    item.PreservationError = step;
                    log.LogWarning("Media {Id} preservation remains pending at {Stage} ({Error}).", item.Id, step, error.GetType().Name);
                    // Failed SaveChanges can leave added capture/custody entries; do not commit them through the alert save.
                    foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added && e.Entity is EvidenceItem or CustodyEvent).ToList()) entry.State = EntityState.Detached;
                }
                await coverage.DisposeAsync();
                var alerts = await EscalateBlockedAsync(item, @case, now, cancellationToken);
                if (captured && alerts == "accepted")
                {
                    item.PreservationCompletedAt = now; item.NextPreservationAt = null; item.PreservationError = null;
                    Audit.Record(db, now, null, "system", "media.preservation-completed", "media", item.Id.ToString());
                }
                else if (needsReview || captured && alerts is "unknown" or "rejected")
                {
                    item.NextPreservationAt = null;
                    item.PreservationError ??= "alert-" + alerts;
                }
                else item.PreservationError ??= "alert-unavailable";
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (PreservationPause)
            {
                item.PreservationError = "development-pause"; item.NextPreservationAt = now.AddMinutes(2);
                await db.SaveChangesAsync(cancellationToken);
            }
            await AttachmentChangedAsync(item, now, cancellationToken);
            await Profiles.ProfilePrivacy.CaptureAsync(db, item.AccountId, now, ProfileChangeOrigin.System, cancellationToken);
        }
    }

    /// <summary>
    /// D518 (Q213): a blocked report image no report names yet (screening can finish before the report is sent). It is sealed
    /// now and nothing is set on the reporter: no case, no hold, no restriction. It then waits for a report to name it (the
    /// report runs the known-content route on the reported member). DEFAULT: once no report can name it any more (removed, or
    /// past the link window and its purge margin) it is escalated with ids only, with no case and no subject.
    /// </summary>
    private async Task UnlinkedReportImageAsync(MediaItem item, Retention.PreservationLease coverage, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await coverage.DisposeAsync(); // Never upgrade a shared barrier: sealing takes its own.
        try
        {
            PausePreservation("blocked-save");
            await SealBlockedAsync(item, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (PreservationPause)
        {
            item.PreservationError = "development-pause"; item.NextPreservationAt = now.AddMinutes(2);
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException or CryptographicException or FormatException or DbUpdateException)
        {
            item.PreservationError = "seal-unavailable";
            log.LogWarning("Media {Id} preservation remains pending at {Stage} ({Error}).", item.Id, "seal-unavailable", error.GetType().Name);
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        if (!ReportEvidencePolicy.NeverLinked(item, now))
        {
            // Checked again when the window and its margin have passed, or at once when a report names it or the reporter removes it.
            var due = item.CreatedAt + ReportEvidencePolicy.PurgeAfter + TimeSpan.FromMinutes(1);
            (item.NextPreservationAt, item.PreservationError) = (due > now ? due : now.AddMinutes(1), "awaiting-report");
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        var alerts = await EscalateBlockedAsync(item, null, now, cancellationToken);
        if (alerts == "accepted")
        {
            item.PreservationCompletedAt = now; item.NextPreservationAt = null; item.PreservationError = null;
            Audit.Record(db, now, null, "system", "media.preservation-completed", "media", item.Id.ToString(), "report-image-unlinked");
        }
        else if (alerts is "unknown" or "rejected") { item.NextPreservationAt = null; item.PreservationError = "alert-" + alerts; }
        else item.PreservationError = "alert-unavailable";
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task SealBlockedAsync(MediaItem item, CancellationToken cancellationToken)
    {
        if (Store is null) throw new InvalidOperationException("store-unavailable");
        var keys = services.GetRequiredService<Evidence.EvidenceKeys>();
        if (keys.CurrentVersion is not { } version) throw new InvalidOperationException("key-unavailable");
        var target = MediaKeys.Evidence(item.Id);
        var sealedBytes = await Store.GetAsync(target, cancellationToken);
        if (sealedBytes is null)
        {
            if (item.ObjectKey is null || item.ObjectKey.StartsWith("evidence/", StringComparison.Ordinal)) throw new IOException("evidence-unavailable");
            var data = await Store.GetAsync(item.ObjectKey, cancellationToken) ?? throw new IOException("source-unavailable");
            if (!MediaPolicy.Hash(data).SequenceEqual(item.Sha256)) throw new CryptographicException("source-changed");
            item.PreservationSourceKey ??= item.ObjectKey;
            sealedBytes = EvidenceSeal.Seal(version, keys.Encryption[version], Convert.ToBase64String(data));
            await Store.PutAsync(target, sealedBytes, "application/octet-stream", cancellationToken);
        }
        // Restricted integrity verification only. No view/export/scan of this material is enabled.
        var verified = Convert.FromBase64String(EvidenceSeal.Open(keys.Encryption, sealedBytes));
        if (!MediaPolicy.Hash(verified).SequenceEqual(item.Sha256)) throw new CryptographicException("evidence-changed");
        CryptographicOperations.ZeroMemory(verified);
        if (item.ObjectKey != target) item.PreservationSourceKey ??= item.ObjectKey;
        item.ObjectKey = target;
        await db.SaveChangesAsync(cancellationToken); // Commit canonical evidence location before source deletion.
        await using var disposalBarrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken);
        if (item.PreservationSourceKey is { } source && source != target)
        {
            if (!await Store.DeleteAsync(source, cancellationToken)) throw new IOException("source-delete-failed");
            item.PreservationSourceKey = null;
            await db.SaveChangesAsync(cancellationToken);
        }
        // A process can stop after writing a publication copy but before committing its location.
        // Under the shared lifecycle lease neither deterministic clear location may survive sealing.
        foreach (var clear in new[] { MediaKeys.Quarantine(item.Id), MediaKeys.Photo(item.Id) })
            if (!await Store.DeleteAsync(clear, cancellationToken)) throw new IOException("clear-copy-delete-failed");
    }

    /// <summary>The escalation email (ids only). With no case (D518: a report image no report named) it names the image instead.</summary>
    private async Task<string> EscalateBlockedAsync(MediaItem item, ModerationCase? @case, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var config = services.GetRequiredService<IConfiguration>();
        var addresses = new[] { (Slot: "primary", Address: config["Moderation:EscalationEmail"]), (Slot: "backup", Address: config["Moderation:EscalationBackupEmail"]) }
            .Where(a => !string.IsNullOrWhiteSpace(a.Address)).Select(a => (a.Slot, Address: a.Address!.Trim()))
            .DistinctBy(a => a.Address, StringComparer.OrdinalIgnoreCase).ToList();
        if (addresses.Count == 0) return "retry";
        var legacyRecorded = item.PreservationLegacy == true && @case?.EscalatedAt is not null
            && await db.AuditEntries.AnyAsync(a => a.Action == "case.escalated" && a.TargetId == @case!.Id.ToString(), cancellationToken);
        var outcomes = new List<string>();
        foreach (var (slot, address) in addresses)
        {
            var delivery = await db.MediaEscalationDeliveries.FindAsync([item.Id, slot], cancellationToken);
            if (delivery is null)
            {
                db.MediaEscalationDeliveries.Add(delivery = new MediaEscalationDelivery { MediaId = item.Id, Slot = slot, Status = legacyRecorded ? "legacy-recorded" : "pending", UpdatedAt = now });
                await db.SaveChangesAsync(cancellationToken);
            }
            if (delivery.Status == "attempting") { delivery.Status = "unknown"; await db.SaveChangesAsync(cancellationToken); }
            if (delivery.Status is "pending" or "retry")
            {
                delivery.Status = "attempting"; delivery.Attempts++; delivery.UpdatedAt = now;
                await db.SaveChangesAsync(cancellationToken);
                EmailOutcome outcome;
                try
                {
                    var branding = EmailBranding.Read(key => config[key]);
                    outcome = await services.GetRequiredService<IEmailSender>().SendOutcomeAsync(@case is null
                        ? new EmailMessage(address, "Swoovr serious safety incident: acknowledgement needed",
                            $"A Serious Safety Incident needs review. If anyone may be in immediate danger, act before routine work.\n\nMedia: {item.Id}\nCategory: report-image-known-content\nQueue: Admin\n\nAn image attached while making a report matched known content, and no report included it, so no case was opened. It is sealed. Review its preservation status with the media recovery tools. No image or member details are included.",
                            UnlinkedEscalationHtml(branding, item.Id))
                        : new EmailMessage(address,
                        "Swoovr serious safety incident: acknowledgement needed",
                        $"A Serious Safety Incident needs review. If anyone may be in immediate danger, act before routine work.\n\nCase: {@case.Id}\nCategory: media-known-content\nQueue: Admin\n\nReview preservation status in the Swoovr admin app and acknowledge the case. No image or member details are included.",
                        // Issue 355 (12-staff-urgent-report, media preservation variant).
                        Swoovr.Api.Moderation.ModerationEndpoints.EscalationHtml(branding, true, @case.Id, "media-known-content", "Admin", "No image or member details are included.")), cancellationToken);
                }
                catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException) { outcome = new("unknown"); }
                delivery.Status = outcome.Status is "accepted" or "retry" or "rejected" ? outcome.Status : "unknown";
                using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await db.SaveChangesAsync(persist.Token);
            }
            outcomes.Add(delivery.Status);
        }
        if (@case is null)
        {
            if (outcomes.Contains("accepted") && !await db.AuditEntries.AnyAsync(a => a.Action == "media.escalated" && a.TargetId == item.Id.ToString(), cancellationToken))
            {
                Audit.Record(db, now, null, "system", "media.escalated", "media", item.Id.ToString(), "report-image-unlinked");
                await db.SaveChangesAsync(cancellationToken);
            }
        }
        else if (outcomes.Any(s => s is "accepted" or "legacy-recorded") && @case.EscalatedAt is null)
        {
            @case.EscalatedAt = now;
            Audit.Record(db, now, null, "system", "case.escalated", "moderation-case", @case.Id.ToString(), "media-preservation");
            await db.SaveChangesAsync(cancellationToken);
        }
        return outcomes.All(s => s == "accepted") ? "accepted" : outcomes.Any(s => s is "unknown" or "legacy-recorded") ? "unknown" : outcomes.Contains("rejected") ? "rejected" : "retry";
    }

    /// <summary>Issue 355 (12-staff-urgent-report, D518 variant): a report image no report named; ids only, no case.</summary>
    public static string UnlinkedEscalationHtml(EmailBranding branding, Guid media) =>
        EmailHtml.Page(branding, "Review the sealed report image's preservation status.", "Serious safety incident: acknowledgement needed",
            EmailHtml.Note("A Serious Safety Incident needs review. If anyone may be in immediate danger, act before routine work.", strong: true)
            + EmailHtml.Facts(("Media", media.ToString()), ("Category", "report-image-known-content"), ("Queue", "Admin"))
            + EmailHtml.P("An image attached while making a report matched known content, and no report included it, so no case was opened. It is sealed. Review its preservation status with the media recovery tools. No image or member details are included."),
            EmailHtml.StaffFooter);

    /// <summary>Trusted operator command only: reconcile an uncertain result from independent provider evidence.</summary>
    public async Task<bool> ResolveMediaAlertAsync(Guid id, string slot, bool accepted, string note, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (slot is not ("primary" or "backup") || note.Trim().Length is < 20 or > 2000) return false;
        var item = await db.MediaItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken);
        if (item is null || item.PreservationCompletedAt is not null) return false;
        var key = BinaryPrimitives.ReadInt32BigEndian(SHA256.HashData(item.AccountId.ToByteArray()));
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({0x4D454449}, {key})", cancellationToken);
        var delivery = await db.MediaEscalationDeliveries.FindAsync([id, slot], cancellationToken);
        if (delivery is null || delivery.Status is not ("unknown" or "rejected" or "legacy-recorded")) return false;
        delivery.Status = accepted ? "accepted" : "retry";
        delivery.ResolvedAt = now; delivery.ResolutionActor = "cli"; delivery.ResolutionNote = note.Trim(); delivery.UpdatedAt = now;
        var tracked = await db.MediaItems.SingleAsync(i => i.Id == id, cancellationToken);
        tracked.NextPreservationAt = now;
        Audit.Record(db, now, null, "cli", "media.alert-reconciled", "media", id.ToString(), slot + ":" + delivery.Status);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<MediaRecoveryRun> RecoverBlockedSweepAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var due = await db.MediaItems.AsNoTracking().Where(i => i.Status == MediaStatus.Blocked && i.PreservationCompletedAt == null && i.ObjectKey != null
            && (i.PreservationPendingAt != null && i.NextPreservationAt <= now || i.PreservationPendingAt == null && (i.CaseId == null || i.HoldId == null
                || !db.ModerationCases.Any(c => c.Id == i.CaseId && c.EscalatedAt != null)
                || !db.EvidenceItems.Any(e => e.HoldId == i.HoldId && e.Kind == "media-item" && e.RecordId == i.Id.ToString()))))
            .OrderBy(i => i.CreatedAt).Select(i => i.Id).Take(100).ToListAsync(cancellationToken);
        foreach (var id in due) { await RecoverBlockedAsync(id, now, cancellationToken); db.ChangeTracker.Clear(); }
        return new(await db.MediaItems.CountAsync(i => i.PreservationCompletedAt != null, cancellationToken),
            await db.MediaItems.CountAsync(i => i.PreservationPendingAt != null && i.PreservationCompletedAt == null && i.NextPreservationAt != null, cancellationToken),
            await db.MediaItems.CountAsync(i => i.PreservationPendingAt != null && i.PreservationCompletedAt == null && i.NextPreservationAt == null, cancellationToken));
    }
}
