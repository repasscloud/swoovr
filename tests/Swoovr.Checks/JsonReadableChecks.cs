extern alias AdminHost;
using System.Text.Json.Nodes;
using JsonReadableText = AdminHost::Swoovr.Admin.JsonReadableText;

/// <summary>Issue 666: the admin case page's readable view of stored JSON (labels, values, tables, fallbacks).</summary>
static class JsonReadableChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("json readable: " + name); count++; }
        Check(JsonReadableText.Humanise("displayName") == "Display name", "camelCase keys");
        Check(JsonReadableText.Humanise("VenueOrArea") == "Venue or area", "PascalCase keys");
        Check(JsonReadableText.Humanise("meetingSafetySessionId") == "Meeting safety session ID", "ID stays capitals");
        Check(JsonReadableText.Humanise("photo_url") == "Photo URL", "snake_case keys and acronyms");
        Check(JsonReadableText.Humanise("expectedSourceSHA256") == "Expected source SHA256", "a run of capitals stays together");
        Check(JsonReadableText.Humanise("mediaIds") == "Media IDs", "IDs");
        Check(JsonReadableText.Humanise("") == "—", "an empty key is a dash");
        Check(JsonReadableText.Value(JsonValue.Create(true)) == "Yes" && JsonReadableText.Value(JsonValue.Create(false)) == "No", "booleans");
        Check(JsonReadableText.Value(null) == "—" && JsonReadableText.Value(JsonValue.Create("  ")) == "—", "null and blank are a dash");
        Check(JsonReadableText.Value(JsonValue.Create("2026-10-17")) == "17 Oct 2026", "a date");
        Check(JsonReadableText.Value(JsonValue.Create("2026-10-17T09:30:00+10:00")) == "16 Oct 2026, 23:30 UTC", "a date-time in UTC");
        Check(JsonReadableText.Value(JsonValue.Create("2026-13-40")) == "2026-13-40", "not a date stays as written");
        Check(JsonReadableText.Value(JsonValue.Create("<b>hi</b>")) == "<b>hi</b>", "text is not changed (Razor encodes it)");
        Check(JsonReadableText.Value(JsonValue.Create(12.5)) == "12.5", "numbers");
        Check(JsonReadableText.Parse("{not json") is null && JsonReadableText.Parse(null) is null && JsonReadableText.Parse("") is null, "invalid JSON falls back");
        Check(!JsonReadableText.IsStructured(JsonReadableText.Parse("\"plain\"")), "a bare value is shown as text");
        var rows = (JsonArray)JsonReadableText.Parse("""[{"at":"2026-10-17T00:00:00Z","ok":true},{"at":null,"note":"late"}]""")!;
        Check(JsonReadableText.TableColumns(rows) is ["at", "ok", "note"], "uniform objects are a table with every column");
        Check(JsonReadableText.TableColumns((JsonArray)JsonReadableText.Parse("""[{"a":{"b":1}}]""")!) is null, "nested objects are a list");
        Check(JsonReadableText.TableColumns((JsonArray)JsonReadableText.Parse("""[1,2]""")!) is null, "plain values are a list");
        Console.WriteLine($"PASS: admin readable JSON ({count} checks).");
    }
}
