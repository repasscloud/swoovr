extern alias AdminHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using ImageProcessingText = AdminHost::Swoovr.Admin.ImageProcessingText;
using Swoovr.Api.Ticketing;
using Swoovr.Domain;

/// <summary>
/// D467 (#376, D379): the ClamAV signature freshness classifier (24 h stale, 96 h expired, reported only), the marker
/// parser and the monitor's once-per-change warning. Temporary marker files only; no ClamAV.
/// </summary>
static class ScannerFreshnessChecks
{
    public static void Run()
    {
        var count = 0; void Expect(bool ok, string name) { if (!ok) throw new Exception(name); count++; }
        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        Expect(ScannerFreshness.Classify(now, now) == ScannerFreshnessState.Fresh, "fresh right after a check");
        Expect(ScannerFreshness.Classify(now.AddHours(-24).AddSeconds(1), now) == ScannerFreshnessState.Fresh, "fresh just under 24 hours");
        Expect(ScannerFreshness.Classify(now.AddHours(-24), now) == ScannerFreshnessState.Stale, "stale at exactly 24 hours (the alert)");
        Expect(ScannerFreshness.Classify(now.AddHours(-96).AddSeconds(1), now) == ScannerFreshnessState.Stale, "still stale just under 96 hours");
        Expect(ScannerFreshness.Classify(now.AddHours(-96), now) == ScannerFreshnessState.Expired, "expired at exactly 96 hours");
        Expect(ScannerFreshness.Classify(now.AddDays(-30), now) == ScannerFreshnessState.Expired, "expired long after");
        Expect(ScannerFreshness.Classify(null, now) == ScannerFreshnessState.Unknown, "unknown without a marker");
        Expect(ScannerFreshness.Classify(now.AddMinutes(4), now) == ScannerFreshnessState.Fresh, "a small clock skew is still fresh");
        Expect(ScannerFreshness.Classify(now.AddHours(1), now) == ScannerFreshnessState.Unknown, "a check in the future is unknown, not fresh");

        var reading = ScannerFreshness.Parse("checked_at=2026-11-29T10:00:00Z\ndaily=28195\nresult=ok\n", "failed_at=2026-11-28T08:00:00Z\nexit_code=11\n");
        Expect(reading.LastCheckAt == new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero) && reading.DailyVersion == "28195" && reading.Result == "ok", "marker parsed");
        Expect(reading.LastErrorAt == new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero) && reading.LastErrorCode == "11", "error marker parsed");
        Expect(ScannerFreshness.Parse("checked_at=2026-11-29T10:00:00Z\r\ndaily=\r\n", null) is { LastCheckAt: not null, DailyVersion: null, LastErrorAt: null }, "CRLF and an empty daily version");
        foreach (var garbage in new[] { "", "garbage", "checked_at=yesterday", "checked_at=2026-11-29 10:00:00", "checked_at=2026-13-40T99:00:00Z", "\0\0\0", "checked_at=" + new string('9', 2000) })
            Expect(ScannerFreshness.Classify(ScannerFreshness.Parse(garbage, null).LastCheckAt, now) == ScannerFreshnessState.Unknown, "garbage marker is unknown: " + garbage[..Math.Min(20, garbage.Length)]);
        Expect(ScannerFreshness.Parse("checked_at=2026-11-29T10:00:00Z\ndaily=<script>\nresult=$(rm -rf)", "exit_code=1; drop").DailyVersion is null, "unsafe daily value dropped");
        Expect(ScannerFreshness.Parse("checked_at=2026-11-29T10:00:00Z\nresult=$(rm -rf)", "exit_code=1; drop") is { Result: null, LastErrorCode: null }, "unsafe result and exit code dropped");

        // The monitor: reads the files, caches, and warns once per change to stale, expired or unknown.
        var directory = Directory.CreateTempSubdirectory("swoovr-freshness-");
        try
        {
            var marker = Path.Combine(directory.FullName, ".swoovr-last-check");
            var clock = new Clock(now);
            var log = new Lines();
            var monitor = new ScannerFreshnessMonitor(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Attachments:Scanning:FreshnessMarkerPath"] = marker }).Build(), clock, log);
            var missing = monitor.Read();
            Expect(missing is { State: "unknown", Configured: true, LastCheckAt: null }, "no marker yet is unknown");
            Expect(log.Warnings == 1, "unknown is warned once");
            File.WriteAllText(marker, "checked_at=2026-11-29T11:00:00Z\ndaily=28195\nresult=ok\n");
            Expect(monitor.Read().State == "unknown", "cached for a minute");
            clock.Now = now.AddMinutes(2);
            Expect(monitor.Read() is { State: "fresh", DailyVersion: "28195" }, "fresh once the marker appears");
            Expect(log.Warnings == 1 && log.Information == 1, "recovery logged as information, not a warning");
            clock.Now = now.AddHours(30);
            Expect(monitor.Read().State == "stale", "stale after 24 hours without a check");
            clock.Now = now.AddHours(31);
            Expect(monitor.Read().State == "stale" && log.Warnings == 2, "stale warned once, not on every read");
            File.WriteAllText(Path.Combine(directory.FullName, ".swoovr-last-error"), "failed_at=2026-11-30T16:00:00Z\nexit_code=11\n");
            clock.Now = now.AddHours(100);
            var expired = monitor.Read();
            Expect(expired is { State: "expired", LastErrorCode: "11" } && log.Warnings == 3, "expired warned once with the last error");
            Expect(log.Last.Contains("not enforced", StringComparison.Ordinal), "the warning says the gate isn't enforced");
            Expect(ImageProcessingText.Signatures(expired, clock.Now).StartsWith("Not checked for over 4 days", StringComparison.Ordinal), "staff text for expired");
            Expect(ImageProcessingText.SignaturesHelp(expired).Contains("exit code 11", StringComparison.Ordinal), "staff help names the updater error");
            File.WriteAllText(marker, new string('x', ScannerFreshness.MaxMarkerChars + 1));
            clock.Now = now.AddHours(101);
            Expect(monitor.Read().State == "unknown" && log.Warnings == 4, "an oversized marker is not read");

            var unconfigured = new ScannerFreshnessMonitor(new ConfigurationBuilder().Build(), clock, new Lines()).Read();
            Expect(unconfigured is { State: "unknown", Configured: false }, "no marker path is unknown and not configured");
            Expect(ImageProcessingText.Signatures(unconfigured, clock.Now) == "Not reported on this server", "staff text without a marker path");
        }
        finally { directory.Delete(recursive: true); }
        Console.WriteLine($"PASS scanner freshness: {count} classifier, marker and alert checks (observe-only).");
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Lines : ILogger<ScannerFreshnessMonitor>
    {
        public int Warnings, Information;
        public string Last = "";
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings++;
            if (logLevel == LogLevel.Information) Information++;
            Last = formatter(state, exception);
        }
    }
}
