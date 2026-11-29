using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Swoovr.Admin;

/// <summary>Issue 666: turns stored JSON (case evidence snapshots, profile versions) into words staff can read without knowing
/// JSON. Keys become labels ("displayName" → "Display name"), true/false become Yes/No, ISO dates are formatted, empty values
/// are a dash. Nothing is dropped or reworded beyond that: the raw JSON stays one click away on the page.</summary>
public static class JsonReadableText
{
    public const string Empty = "—";

    /// <summary>The parsed document, or null when the text isn't JSON (the page then shows the text as it is).</summary>
    public static JsonNode? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (JsonException) { return null; }
    }

    /// <summary>True when the text is a JSON object or array (worth a readable view); a bare value is shown as text.</summary>
    public static bool IsStructured(JsonNode? node) => node is JsonObject or JsonArray;

    /// <summary>"displayName" → "Display name", "VenueOrArea" → "Venue or area", "meetingSafetySessionId" → "Meeting safety
    /// session ID", "photo_url" → "Photo URL". Runs of capitals (acronyms) stay as they are.</summary>
    public static string Humanise(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return Empty;
        var words = new List<string>();
        var current = new StringBuilder();
        void Flush() { if (current.Length > 0) { words.Add(current.ToString()); current.Clear(); } }
        for (var i = 0; i < key.Length; i++)
        {
            var c = key[i];
            if (c is '_' or '-' or ' ' or '.') { Flush(); continue; }
            if (current.Length > 0)
            {
                var previous = current[^1];
                var nextIsLower = i + 1 < key.Length && char.IsLower(key[i + 1]);
                var boundary = (char.IsUpper(c) && (char.IsLower(previous) || char.IsDigit(previous)))
                    || (char.IsUpper(c) && char.IsUpper(previous) && nextIsLower);
                if (boundary) Flush();
            }
            current.Append(c);
        }
        Flush();
        if (words.Count == 0) return Empty;
        var shaped = words.Select((word, index) => Word(word, index == 0)).ToArray();
        return string.Join(' ', shaped);
    }

    private static readonly HashSet<string> Acronyms = new(StringComparer.OrdinalIgnoreCase) { "id", "ids", "url", "uri", "ip", "sha256", "utc", "dob", "mfa", "sms", "api" };

    private static string Word(string word, bool first)
    {
        if (Acronyms.Contains(word)) return word.Equals("ids", StringComparison.OrdinalIgnoreCase) ? "IDs" : word.ToUpperInvariant();
        if (word.Length > 1 && word.All(c => !char.IsLetter(c) || char.IsUpper(c))) return word; // already an acronym
        var lower = word.ToLowerInvariant();
        return first ? char.ToUpperInvariant(lower[0]) + lower[1..] : lower;
    }

    /// <summary>A single value as text: Yes/No, a dash for null or empty text, ISO dates as "17 Oct 2026" or
    /// "17 Oct 2026, 09:30 UTC", numbers in invariant form, everything else as written.</summary>
    public static string Value(JsonNode? node)
    {
        if (node is null) return Empty;
        if (node is not JsonValue value) return node.ToJsonString();
        switch (value.GetValueKind())
        {
            case JsonValueKind.True: return "Yes";
            case JsonValueKind.False: return "No";
            case JsonValueKind.Null: return Empty;
            case JsonValueKind.Number: return value.ToJsonString();
            case JsonValueKind.String:
                var text = value.GetValue<string>();
                return string.IsNullOrWhiteSpace(text) ? Empty : Date(text) ?? text;
            default: return value.ToJsonString();
        }
    }

    /// <summary>An ISO 8601 date or date-time as staff read it; null when the text isn't one.</summary>
    public static string? Date(string text)
    {
        if (text.Length < 10 || !char.IsDigit(text[0]) || text[4] != '-' || text[7] != '-') return null;
        if (text.Length == 10)
            return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                ? day.ToString("d MMM yyyy", CultureInfo.InvariantCulture) : null;
        if (text[10] != 'T' && text[10] != ' ') return null;
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)) return null;
        return at.UtcDateTime.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture) + " UTC";
    }

    /// <summary>The columns for showing an array as a compact table: every item is an object whose values are all single
    /// values (no nesting), with at most eight distinct keys in first-seen order. Null when it should be a list instead.</summary>
    public static IReadOnlyList<string>? TableColumns(JsonArray array)
    {
        if (array.Count == 0) return null;
        var columns = new List<string>();
        foreach (var item in array)
        {
            if (item is not JsonObject row) return null;
            foreach (var (key, cell) in row)
            {
                if (cell is JsonObject or JsonArray) return null;
                if (!columns.Contains(key)) columns.Add(key);
            }
        }
        return columns.Count is > 0 and <= 8 ? columns : null;
    }
}
