using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Evidence;

/// <summary>
/// Q206 (D521, #742): every report seals what it captures (the reported messages, profile, photo or album, meet-up plans,
/// shared albums, meeting-safety context and the report's images) into evidence_items with the evidence key, in the report's
/// own transaction. The case keeps a reference row per item: its id, kind, SHA-256, the media it names and when it was
/// captured, never plain content. The sealed item has no hold; it belongs to its case and report and is disposed with the
/// case content (SafetyRetention), unless a hold applies, whose own copies follow the hold. Staff read it opened, through
/// the case access rules, and the read is audited.
/// </summary>
public static class ReportEvidence
{
    public const string Source = "case_evidence";

    /// <summary>Thrown when the evidence key is missing: a report is refused rather than kept in plain text.</summary>
    public sealed class Unavailable() : Exception("Evidence keys are not configured.");

    /// <summary>Seals one snapshot and adds its reference row. Both are saved by the caller's SaveChanges.</summary>
    public static CaseEvidence SealReport(SwoovrDbContext db, EvidenceKeys keys, Guid caseId, Guid reportId, string kind, string json, Guid[] mediaIds, DateTimeOffset now)
    {
        if (keys.CurrentVersion is not { } version) throw new Unavailable();
        var hash = EvidenceSeal.Hash(json);
        var row = new CaseEvidence { Id = Guid.NewGuid(), CaseId = caseId, ReportId = reportId, Kind = kind, MediaIds = mediaIds, CapturedAt = now, Sha256 = hash };
        var item = new EvidenceItem
        {
            Id = Guid.NewGuid(), HoldId = null, CaseId = caseId, ReportId = reportId, Capture = 0, Kind = kind, Source = Source, RecordId = row.Id.ToString(),
            AccountId = null, CapturedAt = now, CapturedBy = null, Sha256 = hash, Sealed = EvidenceSeal.Seal(version, keys.Encryption[version], json),
        };
        row.EvidenceItemId = item.Id;
        db.EvidenceItems.Add(item);
        db.CaseEvidence.Add(row);
        return row;
    }

    /// <summary>
    /// The rows with their content: a plain row as it is, a sealed one opened and checked against its SHA-256. Returned rows
    /// are detached copies (never saved back). Throws when a sealed copy is missing, can't be opened or doesn't match.
    /// </summary>
    public static async Task<List<CaseEvidence>> OpenAsync(SwoovrDbContext db, EvidenceKeys keys, IQueryable<CaseEvidence> rows, CancellationToken cancellationToken)
    {
        var list = await rows.AsNoTracking().ToListAsync(cancellationToken);
        var ids = list.Where(e => e.EvidenceItemId is not null).Select(e => e.EvidenceItemId!.Value).ToList();
        if (ids.Count == 0) return list;
        var items = await db.EvidenceItems.AsNoTracking().Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, cancellationToken);
        foreach (var row in list.Where(e => e.EvidenceItemId is not null))
        {
            if (!items.TryGetValue(row.EvidenceItemId!.Value, out var item) || item.CaseId != row.CaseId || item.ReportId != row.ReportId)
                throw new InvalidOperationException("Sealed case evidence is missing.");
            var json = EvidenceSeal.Open(keys.Encryption, item.Sealed);
            if (!CryptographicOperations.FixedTimeEquals(EvidenceSeal.Hash(json), item.Sha256) || row.Sha256 is null || !CryptographicOperations.FixedTimeEquals(row.Sha256, item.Sha256))
                throw new InvalidOperationException("Sealed case evidence failed its integrity check.");
            row.Snapshot = json;
        }
        return list;
    }

    /// <summary>The content of one row (plain, or opened from its sealed copy), for hold capture.</summary>
    public static async Task<string> ContentAsync(SwoovrDbContext db, EvidenceKeys keys, CaseEvidence row, CancellationToken cancellationToken) =>
        row.EvidenceItemId is null ? row.Snapshot ?? "" : (await OpenAsync(db, keys, db.CaseEvidence.Where(e => e.Id == row.Id), cancellationToken)).Single().Snapshot!;

    /// <summary>
    /// The one-off operator job (D521): seals the plain snapshots reports wrote before Q206 and replaces them with references.
    /// Content-removal markers (ids only) stay plain, as new ones do. A legacy row whose media references can't be read is
    /// left for review rather than guessed. Safe to run twice; a dry run counts without changing anything.
    /// </summary>
    public static async Task<BackfillRun> BackfillAsync(SwoovrDbContext db, EvidenceKeys keys, DateTimeOffset now, bool dryRun, CancellationToken cancellationToken)
    {
        if (keys.CurrentVersion is null) throw new Unavailable();
        var (sealedRows, review) = (0, 0);
        var cases = await db.CaseEvidence.AsNoTracking().Where(e => e.EvidenceItemId == null && e.Snapshot != null && e.Kind != "content-removal")
            .Select(e => e.CaseId).Distinct().ToListAsync(cancellationToken);
        foreach (var caseId in cases)
        {
            await using var barrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken);
            await using var caseMutex = await Retention.PreservationLease.CaseAsync(db, caseId, cancellationToken);
            await using var transaction = dryRun ? null : await db.Database.BeginTransactionAsync(cancellationToken);
            var rows = await db.CaseEvidence.Where(e => e.CaseId == caseId && e.EvidenceItemId == null && e.Snapshot != null && e.Kind != "content-removal").ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                var media = row.MediaIds;
                if (media is null)
                {
                    var references = ReviewMediaReferences.Read(row.Kind, row.Snapshot!);
                    if (!references.Known) { review++; continue; }
                    media = references.Ids.ToArray();
                }
                sealedRows++;
                if (dryRun) continue;
                // Sealed in place: the reference keeps the original row's id, so anything that recorded it still finds it.
                var hash = EvidenceSeal.Hash(row.Snapshot!);
                var version = keys.CurrentVersion!.Value;
                var item = new EvidenceItem
                {
                    Id = Guid.NewGuid(), HoldId = null, CaseId = row.CaseId, ReportId = row.ReportId, Capture = 0, Kind = row.Kind, Source = Source, RecordId = row.Id.ToString(),
                    AccountId = null, CapturedAt = row.CapturedAt, CapturedBy = null, Sha256 = hash, Sealed = EvidenceSeal.Seal(version, keys.Encryption[version], row.Snapshot!),
                };
                db.EvidenceItems.Add(item);
                (row.Snapshot, row.EvidenceItemId, row.Sha256, row.MediaIds) = (null, item.Id, hash, media);
            }
            if (dryRun) continue;
            Audit.Record(db, now, null, "operator", "evidence.reports-sealed", "moderation-case", caseId.ToString(), null);
            await db.SaveChangesAsync(cancellationToken);
            await transaction!.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
        }
        return new(sealedRows, review, dryRun);
    }

    public sealed record BackfillRun(int Sealed, int NeedsReview, bool DryRun);
}
