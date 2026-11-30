using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using Swoovr.Infrastructure.Scanning;

namespace Swoovr.Api.Ticketing;

/// <summary>
/// D336 (#221): ClamAV beside the API (`Attachments:Scanning:ClamAv:Host`/`Port`). Scanning can be switched off only in
/// Development (`Attachments:Scanning:Enabled=false`); hosted environments refuse to start without a scanner
/// (HostingPolicy). Required but unconfigured: every file stays in quarantine.
/// </summary>
public static class AttachmentScanningSetup
{
    public static IServiceCollection AddSwoovrAttachmentScanning(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, bool persistence)
    {
        if (!configuration.GetValue("Attachments:Scanning:Enabled", true))
        {
            if (!environment.IsDevelopment()) throw new InvalidOperationException("Attachments:Scanning:Enabled may be false in Development only.");
            services.AddSingleton<IAttachmentMalwareScanner, DisabledAttachmentScanner>();
        }
        else if (configuration["Attachments:Scanning:ClamAv:Host"] is { Length: > 0 } host)
        {
            var port = configuration.GetValue("Attachments:Scanning:ClamAv:Port", 3310);
            var seconds = configuration.GetValue("Attachments:Scanning:ClamAv:TimeoutSeconds", 120);
            var maximum = configuration.GetValue("Attachments:Scanning:ClamAv:MaxStreamBytes", 160L * 1024 * 1024);
            if (port is < 1 or > 65535 || seconds is < 5 or > 900 || maximum < Swoovr.Contracts.SupportAttachmentPolicy.MaxVideoBytes)
                throw new InvalidOperationException("Invalid Attachments:Scanning:ClamAv settings (the stream limit must cover the largest allowed file).");
            var clamAv = new ClamAvScanner(new(host, port, TimeSpan.FromSeconds(seconds), maximum));
            // D497 (#376): every scan passes the 96-hour freshness gate (`Scanning:FreshnessGate:Enabled`, default off).
            services.AddSingleton(provider => Gate(provider, configuration, clamAv));
            services.AddSingleton<IAttachmentMalwareScanner>(provider => new FreshnessGatedScanner(clamAv, provider.GetRequiredService<ScannerFreshnessGate>()));
            // D467 (#376): the 24-hour signature freshness alert (always reported, whether or not the gate is on).
            if (configuration.GetValue("Attachments:Scanning:FreshnessWatch", true)) services.AddHostedService<ScannerFreshnessWatch>();
        }
        else services.AddSingleton<IAttachmentMalwareScanner, UnconfiguredAttachmentScanner>();
        // No ClamAV (Development's disabled scanner, or unconfigured and failing closed anyway): the gate is off.
        services.TryAddSingleton(provider => Gate(provider, configuration, null));
        services.AddSingleton<SupportAttachmentSignal>();
        services.AddSingleton<ScannerFreshnessMonitor>();
        if (persistence)
        {
            services.AddScoped<SupportAttachmentQuarantine>();
            if (configuration.GetValue("Attachments:Scanning:Worker", true)) services.AddHostedService<SupportAttachmentWorker>();
        }
        return services;
    }

    private static ScannerFreshnessGate Gate(IServiceProvider provider, IConfiguration configuration, IAttachmentMalwareScanner? scanner) =>
        new(configuration, provider.GetRequiredService<ScannerFreshnessMonitor>(), provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<ScannerFreshnessGate>>(), scanner);

    /// <summary>
    /// For monitoring and alerts: 200 when the scanner answers, else 503. Readiness doesn't depend on it. `signatures` is
    /// the D467 freshness reading (fresh, stale, expired or unknown) with the D497 gate (`off`, `armed`, `holding`). Only a
    /// holding gate changes the status code: 503 with status `holding`, because uploads that need the scanner then wait.
    /// </summary>
    public static void Map(WebApplication app) => app.MapGet("/health/attachments", async (HttpContext context, IAttachmentMalwareScanner scanner, ScannerFreshnessGate freshness, IServiceProvider services) =>
    {
        context.Response.Headers.CacheControl = "no-store";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var healthy = await scanner.HealthyAsync(timeout.Token);
        long? waiting = null;
        if (services.GetService<SwoovrDbContext>() is { } db)
            try { waiting = await db.Set<SupportAttachmentHold>().LongCountAsync(h => h.ReleasedAt == null && (h.State == AttachmentScanState.Pending || h.State == AttachmentScanState.Scanning || h.State == AttachmentScanState.Failed), timeout.Token); }
            catch (Exception e) when (e is System.Data.Common.DbException or InvalidOperationException or OperationCanceledException) { }
        var signatures = freshness.Read();
        var status = !healthy ? "unhealthy" : signatures.Gate == "holding" ? "holding" : "healthy";
        return Results.Json(new { status, scanner = scanner.Name, waiting, signatures }, statusCode: status == "healthy" ? 200 : 503);
    });
}
