using System.Globalization;

namespace Swoovr.Domain;

/// <summary>D379/D467 (#376): how recently the malware scanner's signature updater last checked successfully.</summary>
public enum ScannerFreshnessState { Fresh, Stale, Expired, Unknown }

/// <summary>
/// One reading of the marker files the ClamAV wrapper writes (containers/clamav/swoovr-clamav.sh): `.swoovr-last-check`
/// (`checked_at`, `daily`, `daily_built`, `result`) and `.swoovr-last-error` (`failed_at`, `exit_code`).
/// </summary>
public sealed record ScannerFreshnessReading(DateTimeOffset? LastCheckAt, string? DailyVersion, string? Result, DateTimeOffset? LastErrorAt, string? LastErrorCode,
    DateTimeOffset? DailyBuiltAt = null);

/// <summary>D548 (#376): whether the signature database itself is recent, separate from whether the updater ran.</summary>
public enum SignatureDatabaseState { Current, Outdated, Unknown }

/// <summary>
/// D379 thresholds, measured from the last successful update check (an unchanged database is fine). D467 reports them;
/// D497 adds the switchable fail-closed gate (<see cref="ShouldHold"/>, <see cref="MayResume"/>), off by default.
/// </summary>
public static class ScannerFreshness
{
    /// <summary>D379: raise an operational alert after this long without a successful check.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(24);
    /// <summary>D379: the fail-closed point (enforced only when the D497 gate is switched on).</summary>
    public static readonly TimeSpan ExpiredAfter = TimeSpan.FromHours(96);
    /// <summary>A check time this far in the future is a bad clock or a bad file, not a fresh check.</summary>
    public static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(5);
    /// <summary>The marker is a few short lines; anything longer is not ours.</summary>
    public const int MaxMarkerChars = 1024;

    /// <summary>
    /// D548 (DEFAULT): ClamAV publishes a new `daily` database several times a day, so one built more than 3 days ago,
    /// while update checks still succeed, means the mirror or updater is serving an outdated database.
    /// </summary>
    public static readonly TimeSpan DatabaseOutdatedAfter = TimeSpan.FromHours(72);

    /// <summary>D548: Current, Outdated (built over 72 h ago) or Unknown (no readable build time, or one in the future).</summary>
    public static SignatureDatabaseState ClassifyDatabase(DateTimeOffset? dailyBuiltAt, DateTimeOffset now) =>
        dailyBuiltAt is not { } built || built - now > FutureTolerance ? SignatureDatabaseState.Unknown
        : now - built >= DatabaseOutdatedAfter ? SignatureDatabaseState.Outdated : SignatureDatabaseState.Current;

    public static string Name(SignatureDatabaseState state) => state switch
    {
        SignatureDatabaseState.Current => "current",
        SignatureDatabaseState.Outdated => "outdated",
        _ => "unknown",
    };

    public static ScannerFreshnessState Classify(DateTimeOffset? lastCheckAt, DateTimeOffset now)
    {
        if (lastCheckAt is not { } at || at - now > FutureTolerance) return ScannerFreshnessState.Unknown;
        var age = now - at;
        return age >= ExpiredAfter ? ScannerFreshnessState.Expired : age >= StaleAfter ? ScannerFreshnessState.Stale : ScannerFreshnessState.Fresh;
    }

    /// <summary>Reads both markers' text (either may be null). Unreadable values are left null, never guessed.</summary>
    public static ScannerFreshnessReading Parse(string? lastCheck, string? lastError)
    {
        var check = Fields(lastCheck);
        var error = Fields(lastError);
        return new(Time(check, "checked_at"), Token(check, "daily", digitsOnly: true), Token(check, "result", digitsOnly: false),
            Time(error, "failed_at"), Token(error, "exit_code", digitsOnly: true), Built(check));
    }

    /// <summary>D497: the scan failure code while the gate holds scans. A held file is never treated as scanned.</summary>
    public const string HoldFailure = "signatures-expired";

    /// <summary>
    /// D497: whether the gate (when switched on) starts holding scans. Expired always holds. Unknown (no readable marker)
    /// holds only once the API has been up for the expiry window, so a fresh deploy whose scanner hasn't written its first
    /// marker yet isn't blocked, while a marker that never appears still fails closed after 96 hours (DEFAULT, D497).
    /// </summary>
    public static bool ShouldHold(ScannerFreshnessState state, TimeSpan uptime) =>
        state == ScannerFreshnessState.Expired || state == ScannerFreshnessState.Unknown && uptime >= ExpiredAfter;

    /// <summary>D497: a holding gate resumes only after a new successful check (fresh) and a passing scanner health check.</summary>
    public static bool MayResume(ScannerFreshnessState state, bool scannerHealthy) => state == ScannerFreshnessState.Fresh && scannerHealthy;

    /// <summary>The state from its <see cref="Name"/>; anything else is unknown.</summary>
    public static ScannerFreshnessState FromName(string? name) => name switch
    {
        "fresh" => ScannerFreshnessState.Fresh,
        "stale" => ScannerFreshnessState.Stale,
        "expired" => ScannerFreshnessState.Expired,
        _ => ScannerFreshnessState.Unknown,
    };

    public static string Name(ScannerFreshnessState state) => state switch
    {
        ScannerFreshnessState.Fresh => "fresh",
        ScannerFreshnessState.Stale => "stale",
        ScannerFreshnessState.Expired => "expired",
        _ => "unknown",
    };

    private static Dictionary<string, string> Fields(string? text)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(text) || text.Length > MaxMarkerChars) return fields;
        foreach (var line in text.Split('\n'))
        {
            var at = line.IndexOf('=');
            if (at > 0) fields.TryAdd(line[..at].Trim(), line[(at + 1)..].Trim());
        }
        return fields;
    }

    private static DateTimeOffset? Time(Dictionary<string, string> fields, string key) =>
        fields.TryGetValue(key, out var value) && DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) ? at : null;

    // The ClamAV header's build time, `DD Mon YYYY HH-MM +ZZZZ` (for example `29 Nov 2026 06-24 +0000`).
    private static DateTimeOffset? Built(Dictionary<string, string> fields)
    {
        if (!fields.TryGetValue("daily_built", out var value) || value.Length > 32) return null;
        var match = System.Text.RegularExpressions.Regex.Match(value, @"^(\d{2} [A-Z][a-z]{2} \d{4} \d{2})-(\d{2}) ([+-])(\d{2})(\d{2})$");
        if (!match.Success) return null;
        var text = match.Groups[1].Value + ":" + match.Groups[2].Value + " " + match.Groups[3].Value + match.Groups[4].Value + ":" + match.Groups[5].Value;
        return DateTimeOffset.TryParseExact(text, "dd MMM yyyy HH:mm zzz", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var at)
            ? at.ToUniversalTime() : null;
    }

    // Short, plain values only: the marker's text reaches logs and the staff Overview.
    private static string? Token(Dictionary<string, string> fields, string key, bool digitsOnly) =>
        fields.TryGetValue(key, out var value) && value.Length is > 0 and <= 20
        && value.All(c => digitsOnly ? char.IsAsciiDigit(c) : char.IsAsciiLetterOrDigit(c) || c == '-') ? value : null;
}
