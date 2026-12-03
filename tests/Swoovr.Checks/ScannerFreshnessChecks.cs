extern alias AdminHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using ImageProcessingText = AdminHost::Swoovr.Admin.ImageProcessingText;
using Swoovr.Api.Ticketing;
using Swoovr.Domain;

/// <summary>
/// D467 (#376, D379): the ClamAV signature freshness classifier (24 h stale, 96 h expired), the marker parser and the
/// monitor's once-per-change warning; D497: the switchable fail-closed gate. Temporary marker files only; no ClamAV.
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

        // D548 (#376): the database's own build time, reported apart from updater errors.
        var built = ScannerFreshness.Parse("checked_at=2026-11-29T10:00:00Z\ndaily=28195\ndaily_built=29 Nov 2026 06-24 +0000\nresult=ok\n", null);
        Expect(built.DailyBuiltAt == new DateTimeOffset(2026, 11, 29, 6, 24, 0, TimeSpan.Zero), "daily build time parsed");
        Expect(ScannerFreshness.Parse("daily_built=29 Nov 2026 16-24 +1030\n", null).DailyBuiltAt == new DateTimeOffset(2026, 11, 29, 5, 54, 0, TimeSpan.Zero), "build time offset applied");
        foreach (var bad in new[] { "daily_built=", "daily_built=yesterday", "daily_built=29 Nov 2026 06:24 +0000", "daily_built=29 Foo 2026 06-24 +0000", "daily_built=$(rm -rf) +0000", "daily_built=" + new string('1', 40) })
            Expect(ScannerFreshness.Parse(bad, null).DailyBuiltAt is null, "unreadable build time dropped: " + bad[..Math.Min(24, bad.Length)]);
        Expect(ScannerFreshness.Parse("checked_at=2026-11-29T10:00:00Z\n", null).DailyBuiltAt is null, "older markers have no build time");
        Expect(ScannerFreshness.ClassifyDatabase(now.AddHours(-71), now) == SignatureDatabaseState.Current, "a database under 72 hours old is current");
        Expect(ScannerFreshness.ClassifyDatabase(now.AddHours(-72), now) == SignatureDatabaseState.Outdated, "outdated at exactly 72 hours");
        Expect(ScannerFreshness.ClassifyDatabase(null, now) == SignatureDatabaseState.Unknown, "no build time is unknown");
        Expect(ScannerFreshness.ClassifyDatabase(now.AddHours(2), now) == SignatureDatabaseState.Unknown, "a build time in the future is unknown");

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

            // D548: a successful check that leaves an old database is its own warning, once, and shows in Admin.
            File.Delete(Path.Combine(directory.FullName, ".swoovr-last-error"));
            clock.Now = now.AddHours(110);
            File.WriteAllText(marker, "checked_at=" + clock.Now.AddMinutes(-5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) +
                "\ndaily=28195\ndaily_built=29 Nov 2026 06-24 +0000\nresult=ok\n");
            var outdated = monitor.Read();
            Expect(outdated is { State: "fresh", Database: "outdated", DailyBuiltAt: not null }, "fresh checks with an old database are outdated, not stale");
            Expect(log.Last.Contains("database is outdated", StringComparison.Ordinal), "the outdated database is warned separately");
            var outdatedWarnings = log.Warnings;
            clock.Now = now.AddHours(111);
            monitor.Read();
            Expect(log.Warnings == outdatedWarnings, "outdated warned once, not on every read");
            Expect(ImageProcessingText.Signatures(outdated, clock.Now).Contains("outdated", StringComparison.Ordinal), "staff text names the outdated database");
            Expect(ImageProcessingText.SignaturesHelp(outdated).Contains("over 3 days old", StringComparison.Ordinal), "staff help explains an outdated database");

            var unconfigured = new ScannerFreshnessMonitor(new ConfigurationBuilder().Build(), clock, new Lines()).Read();
            Expect(unconfigured is { State: "unknown", Configured: false }, "no marker path is unknown and not configured");
            Expect(ImageProcessingText.Signatures(unconfigured, clock.Now) == "Not reported on this server", "staff text without a marker path");
        }
        finally { directory.Delete(recursive: true); }
        count += Gate(now);
        Console.WriteLine($"PASS scanner freshness: {count} classifier, marker, alert and D497 gate checks.");
    }

    /// <summary>D497: the fail-closed gate in every state, with temporary marker files and a fake scanner (no ClamAV).</summary>
    private static int Gate(DateTimeOffset now)
    {
        var count = 0; void Expect(bool ok, string name) { if (!ok) throw new Exception("D497 gate: " + name); count++; }
        // The pure policy.
        Expect(!ScannerFreshness.ShouldHold(ScannerFreshnessState.Fresh, TimeSpan.FromDays(30)), "fresh never holds");
        Expect(!ScannerFreshness.ShouldHold(ScannerFreshnessState.Stale, TimeSpan.FromDays(30)), "stale alerts but never holds");
        Expect(ScannerFreshness.ShouldHold(ScannerFreshnessState.Expired, TimeSpan.Zero), "expired holds at once");
        Expect(!ScannerFreshness.ShouldHold(ScannerFreshnessState.Unknown, TimeSpan.FromHours(96) - TimeSpan.FromSeconds(1)), "unknown is allowed while the API has been up under 96 h");
        Expect(ScannerFreshness.ShouldHold(ScannerFreshnessState.Unknown, TimeSpan.FromHours(96)), "unknown holds once the API has been up 96 h");
        Expect(ScannerFreshness.MayResume(ScannerFreshnessState.Fresh, true), "fresh and healthy resumes");
        Expect(!ScannerFreshness.MayResume(ScannerFreshnessState.Fresh, false), "fresh but unhealthy stays held");
        Expect(!ScannerFreshness.MayResume(ScannerFreshnessState.Stale, true), "stale and healthy stays held");
        Expect(ScannerFreshness.FromName("expired") == ScannerFreshnessState.Expired && ScannerFreshness.FromName("nonsense") == ScannerFreshnessState.Unknown, "names round-trip");

        var directory = Directory.CreateTempSubdirectory("swoovr-freshness-gate-");
        try
        {
            var marker = Path.Combine(directory.FullName, ".swoovr-last-check");
            void Checked(DateTimeOffset at) => File.WriteAllText(marker, $"checked_at={at.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss'Z'}\ndaily=28200\nresult=ok\n");
            IConfiguration Config(bool? enabled) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Attachments:Scanning:FreshnessMarkerPath"] = marker,
                ["Scanning:FreshnessGate:Enabled"] = enabled?.ToString(),
            }).Build();
            (ScannerFreshnessGate Gate, FakeScanner Inner, FreshnessGatedScanner Scanner, Clock Clock, Lines Log) Build(bool? enabled, bool withScanner = true)
            {
                var clock = new Clock(now);
                var configuration = Config(enabled);
                var log = new Lines();
                var inner = new FakeScanner();
                var gate = new ScannerFreshnessGate(configuration, new ScannerFreshnessMonitor(configuration, clock, log), clock, new GateLines(), withScanner ? inner : null);
                return (gate, inner, new FreshnessGatedScanner(inner, gate), clock, log);
            }
            async Task<MalwareScanResult> Scan(FreshnessGatedScanner scanner) => await scanner.ScanAsync(new MemoryStream([1, 2, 3]));

            // Disabled (the default): reported only, even when expired.
            Checked(now.AddDays(-10));
            var off = Build(null);
            Expect(!off.Gate.Enabled && off.Gate.Read() is { State: "expired", Gate: "off" }, "default is off and reports expired");
            Expect(Scan(off.Scanner).GetAwaiter().GetResult().State == AttachmentScanState.Clean && off.Inner.Scans == 1, "off: an expired marker still scans");
            Expect(off.Log.Last.Contains("not enforced", StringComparison.Ordinal), "off: the warning says the gate isn't enforced");
            var explicitOff = Build(false);
            Expect(!explicitOff.Gate.HoldingAsync().GetAwaiter().GetResult() && explicitOff.Gate.Read().Gate == "off", "explicitly off");
            Expect(!Build(true, withScanner: false).Gate.Enabled, "on without a real scanner stays off");

            // Enabled and fresh, then stale: armed, scanning normally.
            Checked(now.AddHours(-1));
            var on = Build(true);
            Expect(on.Gate.Enabled && on.Gate.Read() is { State: "fresh", Gate: "armed" }, "on and fresh is armed");
            Expect(Scan(on.Scanner).GetAwaiter().GetResult().State == AttachmentScanState.Clean && on.Inner.Scans == 1, "armed scans normally");
            on.Clock.Now = now.AddHours(40);
            Expect(on.Gate.Read() is { State: "stale", Gate: "armed" } && !on.Gate.HoldingAsync().GetAwaiter().GetResult(), "on and stale is armed, not holding");
            Expect(Scan(on.Scanner).GetAwaiter().GetResult().State == AttachmentScanState.Clean && on.Inner.Scans == 2, "stale still scans");

            // Expired: holding. Nothing reaches the scanner and the answer is never clean.
            on.Clock.Now = now.AddHours(97);
            Expect(on.Gate.Read() is { State: "expired", Gate: "holding" }, "on and expired is holding");
            var held = Scan(on.Scanner).GetAwaiter().GetResult();
            Expect(held is { State: AttachmentScanState.Failed, Failure: ScannerFreshness.HoldFailure } && !held.Final && on.Inner.Scans == 2, "holding: failed with the hold code, not scanned");
            Expect(on.Log.Last.Contains("gate is on", StringComparison.Ordinal), "on: the warning says the gate is on");

            // Resume: fresh again but the scanner doesn't answer -> still held; it answers -> resumes and scans normally.
            Checked(on.Clock.Now);
            on.Inner.Healthy = false;
            on.Clock.Now = on.Clock.Now.AddMinutes(2);
            Expect(on.Gate.HoldingAsync().GetAwaiter().GetResult() && on.Inner.HealthChecks == 1, "fresh but unhealthy stays held");
            Expect(on.Gate.Read().Gate == "holding", "still shown as holding");
            on.Inner.Healthy = true;
            Expect(on.Gate.HoldingAsync().GetAwaiter().GetResult() && on.Inner.HealthChecks == 1, "the health check is not repeated within 30 seconds");
            on.Clock.Now = on.Clock.Now.Add(ScannerFreshnessGate.ProbeEvery);
            Expect(!on.Gate.HoldingAsync().GetAwaiter().GetResult() && on.Inner.HealthChecks == 2, "fresh and healthy resumes");
            Expect(on.Gate.Read() is { State: "fresh", Gate: "armed" }, "armed again after resuming");
            Expect(Scan(on.Scanner).GetAwaiter().GetResult().State == AttachmentScanState.Clean && on.Inner.Scans == 3, "scans normally after resuming");

            // Unknown (no marker): allowed while the API has been up under 96 h, held after; a marker alone doesn't resume.
            File.Delete(marker);
            var unknown = Build(true);
            Expect(unknown.Gate.Read() is { State: "unknown", Gate: "armed" } && !unknown.Gate.HoldingAsync().GetAwaiter().GetResult(), "unknown just after start is armed");
            unknown.Clock.Now = now.AddHours(96);
            Expect(unknown.Gate.Read() is { State: "unknown", Gate: "holding" } && unknown.Gate.HoldingAsync().GetAwaiter().GetResult(), "unknown after 96 h up holds");
            Checked(unknown.Clock.Now.AddHours(-30));
            unknown.Clock.Now = unknown.Clock.Now.AddMinutes(2);
            Expect(unknown.Gate.HoldingAsync().GetAwaiter().GetResult() && unknown.Inner.HealthChecks == 0, "a stale marker doesn't resume (needs a fresh check)");

            // Staff text.
            Expect(ImageProcessingText.Gate("off") == "Off" && ImageProcessingText.Gate("armed") == "Armed" && ImageProcessingText.Gate("holding") == "Holding uploads", "staff gate text");
            Expect(ImageProcessingText.SignaturesHelp(on.Gate.Read() with { Gate = "holding" }).StartsWith("Uploads are held", StringComparison.Ordinal), "staff help says uploads are held");
            Expect(ImageProcessingText.SignaturesHelp(on.Gate.Read()).StartsWith("Files are still scanned", StringComparison.Ordinal), "staff help when not holding");
        }
        finally { directory.Delete(recursive: true); }
        return count;
    }

    public sealed class FakeScanner : IAttachmentMalwareScanner
    {
        public bool Healthy = true;
        public int Scans, HealthChecks;
        public string Name => "clamav";
        public Task<bool> HealthyAsync(CancellationToken cancellationToken = default) { HealthChecks++; return Task.FromResult(Healthy); }
        public Task<MalwareScanResult> ScanAsync(Stream content, CancellationToken cancellationToken = default)
        { Scans++; return Task.FromResult(new MalwareScanResult(AttachmentScanState.Clean, Name, "1.5.4", "28200")); }
    }

    private sealed class GateLines : ILogger<ScannerFreshnessGate>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => false;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { }
    }

    public sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public sealed class Lines : ILogger<ScannerFreshnessMonitor>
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
