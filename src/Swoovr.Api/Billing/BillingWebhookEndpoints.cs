namespace Swoovr.Api.Billing;

/// <summary>
/// D571 (issue 793; B096, B097): Stripe calls the API directly, never through the website. The signature is the only thing that
/// lets a call in. The event is saved and answered at once; the worker does the rest. Without billing there is no such address.
/// </summary>
public static class BillingWebhookEndpoints
{
    public const int MaxBytes = 512 * 1024;

    public static void Map(WebApplication app)
    {
        if (!BillingSetup.Enabled(app.Configuration)) return;
        app.MapPost("/api/webhooks/stripe", AcceptAsync);
    }

    public static async Task<IResult> AcceptAsync(HttpRequest http, IServiceProvider services, ILoggerFactory logs, CancellationToken cancellationToken)
    {
        // Without its secret nothing can be checked, so nothing is let in.
        if (services.GetService<BillingInbox>() is not { } inbox) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (http.ContentLength > MaxBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        using var body = new MemoryStream(); var buffer = new byte[16 * 1024]; int read;
        while ((read = await http.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (body.Length + read > MaxBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            body.Write(buffer, 0, read);
        }
        var outcome = await inbox.AcceptAsync(body.ToArray(), http.Headers["Stripe-Signature"].ToString(), cancellationToken);
        if (outcome != BillingEventOutcome.Refused) return Results.Ok();
        // Never the body: anyone can send one.
        logs.CreateLogger("Swoovr.Api.Billing.Webhook").LogWarning("Billing webhook refused: not a genuine event.");
        return Results.BadRequest();
    }
}
