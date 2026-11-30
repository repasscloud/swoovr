using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Swoovr.Api.Ticketing;
using Swoovr.Domain;
using Swoovr.Infrastructure.Media;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D497 (#376): against real PostgreSQL (PersistenceChecks' disposable database), a quarantined support file stays held
/// (pending, no attempt used, never clean) while the freshness gate holds, and is scanned normally once the marker is fresh
/// and the scanner answers. A temporary local media store and marker files; a fake scanner, no ClamAV.
/// </summary>
static class FreshnessGatePersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var directory = Directory.CreateTempSubdirectory("swoovr-gate-persistence-");
        try
        {
            var marker = Path.Combine(directory.FullName, ".swoovr-last-check");
            var start = DateTimeOffset.UtcNow;
            File.WriteAllText(marker, $"checked_at={start.AddDays(-5).UtcDateTime:yyyy-MM-dd'T'HH:mm:ss'Z'}\ndaily=28200\nresult=ok\n");
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Attachments:Scanning:FreshnessMarkerPath"] = marker,
                ["Scanning:FreshnessGate:Enabled"] = "true",
            }).Build();
            var clock = new ScannerFreshnessChecks.Clock(start);
            var inner = new ScannerFreshnessChecks.FakeScanner();
            var gate = new ScannerFreshnessGate(configuration, new ScannerFreshnessMonitor(configuration, clock, new ScannerFreshnessChecks.Lines()), clock,
                NullLogger<ScannerFreshnessGate>.Instance, inner);
            var scanner = new FreshnessGatedScanner(inner, gate);
            await using var provider = new ServiceCollection()
                .AddSingleton<IMediaStore>(new LocalMediaStore(Path.Combine(directory.FullName, "store")))
                .AddSingleton(gate)
                .BuildServiceProvider();

            await using var db = new SwoovrDbContext(options);
            var quarantine = new SupportAttachmentQuarantine(db, provider, scanner, clock, NullLogger<SupportAttachmentQuarantine>.Instance);
            var stored = await quarantine.StoreAsync([new SupportUpload("fictional-receipt.pdf", "application/pdf", "%PDF-1.4 fictional"u8.ToArray()),
                new SupportUpload("fictional-photo.png", "image/png", [0x89, 0x50, 0x4E, 0x47, 1, 2, 3])], default);
            var group = Guid.NewGuid();
            await quarantine.RecordAsync(group, 990001, 1, AttachmentSource.Member, Guid.NewGuid(), false, stored, default);
            async Task<List<SupportAttachmentHold>> Holds() { db.ChangeTracker.Clear(); return await db.Set<SupportAttachmentHold>().AsNoTracking().Where(h => h.GroupId == group).ToListAsync(); }

            // Expired: nothing is claimed or scanned; the files stay pending with no attempt used, and never count as clean.
            clock.Now = start.AddSeconds(1);
            check("D497 expired gate claims nothing", await quarantine.ScanDueAsync(10, default) == 0 && inner.Scans == 0);
            var held = await Holds();
            check("D497 held files stay pending, no attempt used", held.Count == 2 && held.All(h => h.State == AttachmentScanState.Pending && h.Attempts == 0 && h.ScanCompletedAt == null));
            check("D497 held files are not released", await quarantine.ReleaseDueAsync(10, default) == 0 && (await Holds()).All(h => h.ReleasedAt == null));
            check("D497 held files show as checking, not blocked", held.All(h => SupportAttachmentQuarantine.Status(h) == "checking"));
            var refused = false;
            try { await quarantine.RequireCleanAsync("fictional unscanned download"u8.ToArray(), default); }
            catch (TicketingAccessException e) when (e.Status == 503) { refused = true; }
            check("D497 a download needing a new scan is refused while holding", refused && inner.Scans == 0);
            check("D497 no verdict recorded while holding", !await db.Set<AttachmentScanVerdict>().AnyAsync());

            // A hold answer that arrives after a file was claimed (the gate started holding mid-scan) puts it back to pending.
            var lateHold = new SupportAttachmentQuarantine(db, new ServiceCollection().AddSingleton<IMediaStore>(provider.GetRequiredService<IMediaStore>()).BuildServiceProvider(),
                scanner, clock, NullLogger<SupportAttachmentQuarantine>.Instance);
            check("D497 a late hold claims one file", await lateHold.ScanDueAsync(1, default) == 1 && inner.Scans == 0);
            var late = await Holds();
            check("D497 a late hold leaves the file pending without using an attempt",
                late.All(h => h.State == AttachmentScanState.Pending && h.Attempts == 0) && late.Count(h => h.FailureCode == ScannerFreshness.HoldFailure) == 1);

            // Fresh again but the scanner doesn't answer: still held.
            clock.Now = start.AddMinutes(10);
            File.WriteAllText(marker, $"checked_at={clock.Now.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss'Z'}\ndaily=28201\nresult=ok\n");
            inner.Healthy = false;
            check("D497 fresh but unhealthy stays held", await quarantine.ScanDueAsync(10, default) == 0 && inner.Scans == 0 && inner.HealthChecks == 1);

            // Fresh and healthy: resumes, each held file scanned on its own, then released as usual by the worker.
            inner.Healthy = true;
            clock.Now = start.AddMinutes(20);
            check("D497 resumes and scans each held file", await quarantine.ScanDueAsync(10, default) == 2 && inner.Scans == 2);
            var scanned = await Holds();
            check("D497 resumed files have real scan results", scanned.All(h => h is { State: AttachmentScanState.Clean, Scanner: "clamav", SignatureVersion: "28200", Attempts: 0 }));
        }
        finally { directory.Delete(recursive: true); }
    }
}
