namespace Swoovr.Admin;

/// <summary>Plain-language staff text for the image processing status on the Overview. Reason codes come from the API.</summary>
public static class ImageProcessingText
{
    public static string State(string state) => state switch
    {
        "healthy" => "Working normally",
        "degraded" => "Photos are waiting longer than usual",
        "unavailable" => "Not processing photos",
        _ => "Status unknown",
    };

    public static string Summary(string state) => state switch
    {
        "healthy" => "New photos are checked within a minute or two.",
        "degraded" => "The checks are running, but some photos have waited over an hour. They stay private until they're checked.",
        "unavailable" => "A checking service isn't answering. New uploads are refused or wait, and every waiting photo stays private until it's checked.",
        _ => "",
    };

    public static string Service(bool? ready) => ready switch { true => "Answering", false => "Not answering", null => "Unknown" };

    /// <summary>D467: when the malware scanner last checked for new signatures, in words.</summary>
    public static string Signatures(Swoovr.Contracts.SignatureFreshness freshness, DateTimeOffset now)
    {
        var checkedText = freshness.LastCheckAt is { } at ? "last checked " + Ago(now - at) : "no successful check recorded";
        var daily = freshness.DailyVersion is { } version ? " (daily " + version + ")" : "";
        // D548: an outdated database is shown even when the update checks themselves are fine.
        if (freshness.Database == "outdated" && freshness.DailyBuiltAt is { } built) daily += "; database built " + Ago(now - built) + ", outdated";
        return freshness.State switch
        {
            "fresh" => "Up to date, " + checkedText + daily,
            "stale" => "Not checked for over 24 hours, " + checkedText + daily,
            "expired" => "Not checked for over 4 days, " + checkedText + daily,
            _ => freshness.Configured ? "Unknown, " + checkedText : "Not reported on this server",
        };
    }

    /// <summary>D467: what a stale, expired or unknown reading means, and (D497) whether the freshness gate holds uploads.</summary>
    public static string SignaturesHelp(Swoovr.Contracts.SignatureFreshness freshness)
    {
        var error = freshness.LastErrorAt is { } failed ? " The updater last failed at " + AccountLabels.When(failed) + (freshness.LastErrorCode is { } code ? " (exit code " + code + ")." : ".") : "";
        var effect = freshness.Gate == "holding"
            ? "Uploads are held: new photos are refused and support files wait, unscanned and private, until the signatures are updated and the scanner answers."
            : "Files are still scanned and uploads continue.";
        var database = freshness.Database == "outdated"
            ? " The signature database itself is over 3 days old although update checks succeed, so the updater's mirror may be serving an old database."
            : "";
        return effect + " The signature updater should check every 2 hours; ask an operator to look at the clamav service." + database + error;
    }

    /// <summary>D497: the 96-hour freshness gate, in words.</summary>
    public static string Gate(string gate) => gate switch
    {
        "armed" => "Armed",
        "holding" => "Holding uploads",
        _ => "Off",
    };

    private static string Ago(TimeSpan age) => age.TotalMinutes < 1 ? "just now"
        : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago"
        : age.TotalDays < 2 ? $"{(int)age.TotalHours} h ago"
        : $"{(int)age.TotalDays} days ago";

    /// <summary>The last attempt's machine code, in words. Unknown codes are shown as they are.</summary>
    public static string Reason(string code) => code switch
    {
        "waiting" => "Waiting for their first check",
        "unreachable" => "Screening service can't be reached",
        "not-ready" => "Screening service is starting or not ready",
        "not-configured" => "Screening service isn't configured",
        "not-understood" => "Screening service gave an answer we couldn't read",
        "http-401" or "http-403" => "Screening service refused the API's key",
        "http-404" => "Screening service address is wrong (not found)",
        "http-413" => "Photo was too large for the screening service",
        "http-429" => "Screening service rate limit",
        "http-503" => "Screening service busy",
        "known-content-unchecked" => "Known-content check (Project Arachnid) didn't complete",
        "unknown-classification" => "Known-content check gave an unknown answer",
        "nudity-unchecked" => "Nudity check didn't complete",
        "nsfw-unchecked" => "Explicit-content check didn't complete",
        "unknown-label" => "Nudity check gave an unknown label",
        "object-unavailable" => "Stored photo couldn't be read",
        "object-changed" => "Stored photo didn't match its upload",
        _ when code.StartsWith("http-", StringComparison.Ordinal) => "Screening service error (" + code[5..] + ")",
        _ => code,
    };
}
