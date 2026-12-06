namespace Swoovr.Web.Auth;

/// <summary>D549 (#89): RFC 9116 security.txt naming the confirmed support address (D214) as the disclosure contact.</summary>
public static class SecurityTxt
{
    public const string Contact = "mailto:support@swoovr.com";
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(180);

    public static string Render(string? publicOrigin, DateTimeOffset now)
    {
        // Expires is always in the future, rounded to the day so the file is stable for a day at a time.
        var expires = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).Add(Lifetime);
        var lines = new List<string>
        {
            "Contact: " + Contact,
            "Expires: " + expires.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
            "Preferred-Languages: en",
        };
        var origin = publicOrigin?.TrimEnd('/');
        if (Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.AbsolutePath == "/")
            lines.Add("Canonical: " + origin + "/.well-known/security.txt");
        return string.Join("\n", lines) + "\n";
    }

    public static void Map(WebApplication app)
    {
        var origin = app.Configuration["Hosting:PublicOrigin"];
        IResult Serve(HttpContext context)
        {
            context.Response.Headers.CacheControl = "public, max-age=3600";
            return Results.Text(Render(origin, DateTimeOffset.UtcNow), "text/plain; charset=utf-8");
        }
        app.MapGet("/.well-known/security.txt", Serve).AllowAnonymous();
        // RFC 9116 §3: the legacy top-level path redirects to the canonical one.
        app.MapGet("/security.txt", () => Results.Redirect("/.well-known/security.txt", permanent: true)).AllowAnonymous();
    }
}
