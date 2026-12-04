using Swoovr.Contracts;
using Swoovr.Domain;

namespace Swoovr.Api.Ticketing;

/// <summary>
/// D467 (#376, D379), observe-only: reads the marker the ClamAV wrapper writes after each successful signature check
/// (`Attachments:Scanning:FreshnessMarkerPath`, read-only volume; `.swoovr-last-error` beside it) and classifies it.
/// Cached briefly. Logs a structured warning once each time the state changes to Stale, Expired or Unknown (the D379
/// 24-hour alert), and once when it is Fresh again. Never blocks anything itself: the D497 <see cref="ScannerFreshnessGate"/>
/// (off by default) uses this reading to hold scans at 96 hours.
/// </summary>
public sealed class ScannerFreshnessMonitor(IConfiguration configuration, TimeProvider clock, ILogger<ScannerFreshnessMonitor> log)
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(60);
    private readonly Lock gate = new();
    private (DateTimeOffset At, SignatureFreshness Value)? cached;
    private ScannerFreshnessState? reported;
    private SignatureDatabaseState? reportedDatabase;

    public string? MarkerPath { get; } = configuration["Attachments:Scanning:FreshnessMarkerPath"] is { Length: > 0 } path ? path : null;
    private readonly bool gateOn = ScannerFreshnessGate.IsSwitchedOn(configuration);

    public SignatureFreshness Read()
    {
        var now = clock.GetUtcNow();
        lock (gate)
        {
            if (cached is { } hit && now - hit.At < CacheFor) return hit.Value;
            var reading = MarkerPath is { } path
                ? ScannerFreshness.Parse(ReadSmall(path), ReadSmall(Path.Combine(Path.GetDirectoryName(path) ?? ".", ".swoovr-last-error")))
                : new ScannerFreshnessReading(null, null, null, null, null, null);
            var state = ScannerFreshness.Classify(reading.LastCheckAt, now);
            var database = ScannerFreshness.ClassifyDatabase(reading.DailyBuiltAt, now);
            var value = new SignatureFreshness(ScannerFreshness.Name(state), reading.LastCheckAt, reading.DailyVersion, reading.LastErrorAt, reading.LastErrorCode, MarkerPath is not null,
                DailyBuiltAt: reading.DailyBuiltAt, Database: ScannerFreshness.Name(database));
            cached = (now, value);
            Report(state, value, now);
            ReportDatabase(database, value, now);
            return value;
        }
    }

    private void Report(ScannerFreshnessState state, SignatureFreshness value, DateTimeOffset now)
    {
        if (reported == state) return;
        var previous = reported;
        reported = state;
        double? hours = value.LastCheckAt is { } at ? Math.Round((now - at).TotalHours, 1) : null;
        if (state == ScannerFreshnessState.Fresh)
        {
            if (previous is not null)
                log.LogInformation("Malware signatures are fresh again: last successful update check {LastCheckAt} ({AgeHours} h ago), daily {DailyVersion}.", value.LastCheckAt, hours, value.DailyVersion);
            return;
        }
        log.LogWarning("Malware signature freshness is {FreshnessState}: last successful update check {LastCheckAt} ({AgeHours} h ago), daily {DailyVersion}, last updater error {LastErrorAt} (exit {LastErrorCode}), marker {MarkerConfigured}. " +
            "D379 alerts at 24 h and fails closed at 96 h; {GateNote}",
            value.State, value.LastCheckAt, hours, value.DailyVersion, value.LastErrorAt, value.LastErrorCode, value.Configured ? "configured" : "not configured",
            gateOn ? "the freshness gate is on (D497): at 96 h new scans are held until a successful update check and a scanner health check."
                : "the freshness gate is off (Scanning:FreshnessGate:Enabled), so it is not enforced: scanning and uploads continue.");
    }

    /// <summary>
    /// D548 (#376): a database built over 72 hours ago while checks still succeed is a different fault from updater
    /// errors (a stale mirror or a stuck update), so it gets its own warning, once per change. Unknown is not reported:
    /// an unreadable build time is already covered by the freshness state above.
    /// </summary>
    private void ReportDatabase(SignatureDatabaseState state, SignatureFreshness value, DateTimeOffset now)
    {
        if (state == SignatureDatabaseState.Unknown || reportedDatabase == state) return;
        var previous = reportedDatabase;
        reportedDatabase = state;
        double? hours = value.DailyBuiltAt is { } built ? Math.Round((now - built).TotalHours, 1) : null;
        if (state == SignatureDatabaseState.Outdated)
            log.LogWarning("Malware signature database is outdated: daily {DailyVersion} was built {DailyBuiltAt} ({DatabaseAgeHours} h ago) although the last successful update check was {LastCheckAt}. " +
                "Check the updater's mirror; scanning and uploads continue.", value.DailyVersion, value.DailyBuiltAt, hours, value.LastCheckAt);
        else if (previous is not null)
            log.LogInformation("Malware signature database is current again: daily {DailyVersion} built {DailyBuiltAt}.", value.DailyVersion, value.DailyBuiltAt);
    }

    private static string? ReadSmall(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length <= ScannerFreshness.MaxMarkerChars ? File.ReadAllText(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>D467: reads the marker every 15 minutes so the 24-hour alert is logged even when nobody opens a status page.</summary>
public sealed class ScannerFreshnessWatch(ScannerFreshnessMonitor monitor, TimeProvider clock) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, clock);
        do monitor.Read();
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
