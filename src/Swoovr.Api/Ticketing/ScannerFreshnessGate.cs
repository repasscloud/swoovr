using Swoovr.Contracts;
using Swoovr.Domain;

namespace Swoovr.Api.Ticketing;

/// <summary>
/// D497 (#376, D379, D467, D477): the 96-hour fail-closed gate, switched by `Scanning:FreshnessGate:Enabled` (default
/// false). When it's on and the signature marker is expired (or unknown once the API has been up for 96 hours), scans
/// are held: <see cref="FreshnessGatedScanner"/> answers <see cref="ScannerFreshness.HoldFailure"/> without scanning, so
/// no new result counts. It resumes only after the marker is fresh again AND the scanner answers its health check; held
/// files are then scanned one by one as usual, never passed in bulk. One gate per API process (in memory).
/// </summary>
public sealed class ScannerFreshnessGate
{
    /// <summary>How often a holding gate may ask the scanner for its health check while the marker is fresh.</summary>
    public static readonly TimeSpan ProbeEvery = TimeSpan.FromSeconds(30);

    private readonly ScannerFreshnessMonitor monitor;
    private readonly TimeProvider clock;
    private readonly ILogger<ScannerFreshnessGate> log;
    private readonly IAttachmentMalwareScanner? scanner;
    private readonly DateTimeOffset startedAt;
    private readonly SemaphoreSlim probe = new(1, 1);
    private volatile bool holding;
    private DateTimeOffset lastProbe = DateTimeOffset.MinValue;

    /// <param name="scanner">The real scanner (never the gated wrapper). Null when there's no ClamAV: the gate is then off.</param>
    public ScannerFreshnessGate(IConfiguration configuration, ScannerFreshnessMonitor monitor, TimeProvider clock, ILogger<ScannerFreshnessGate> log, IAttachmentMalwareScanner? scanner)
    {
        (this.monitor, this.clock, this.log, this.scanner) = (monitor, clock, log, scanner);
        startedAt = clock.GetUtcNow();
        Enabled = scanner is not null && IsSwitchedOn(configuration);
    }

    /// <summary>The configuration switch (D497). Default false.</summary>
    public static bool IsSwitchedOn(IConfiguration configuration) => configuration.GetValue("Scanning:FreshnessGate:Enabled", false);

    /// <summary>True when switched on and a real scanner is configured.</summary>
    public bool Enabled { get; }

    /// <summary>
    /// Whether scans are held right now. Starts holding at expired (or long-unknown); while holding, checks the scanner's
    /// health (at most every <see cref="ProbeEvery"/>) once the marker is fresh, and resumes when it answers.
    /// </summary>
    public async Task<bool> HoldingAsync(CancellationToken cancellationToken = default)
    {
        if (!Enabled) return false;
        var now = clock.GetUtcNow();
        var state = ScannerFreshness.FromName(monitor.Read().State);
        if (!holding)
        {
            if (!ScannerFreshness.ShouldHold(state, now - startedAt)) return false;
            holding = true;
            log.LogWarning("Malware scanning is held by the freshness gate (D497): signatures are {FreshnessState}. Uploads that need the scanner wait and nothing is treated as clean until a successful update check and a scanner health check.",
                ScannerFreshness.Name(state));
            return true;
        }
        if (state != ScannerFreshnessState.Fresh) return true;
        await probe.WaitAsync(cancellationToken);
        try
        {
            if (!holding) return false;
            if (clock.GetUtcNow() - lastProbe < ProbeEvery) return true;
            lastProbe = clock.GetUtcNow();
            bool healthy;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                try { healthy = await scanner!.HealthyAsync(timeout.Token); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { healthy = false; }
            }
            if (!ScannerFreshness.MayResume(state, healthy)) return true;
            holding = false;
            log.LogInformation("Malware scanning resumed (D497): signatures are fresh and the scanner answers. Held files are scanned as usual.");
            return false;
        }
        finally { probe.Release(); }
    }

    /// <summary>`off`, `armed` or `holding` for Admin and `/health/attachments`. Never probes the scanner.</summary>
    public string Status(SignatureFreshness reading) =>
        !Enabled ? "off"
        : holding || ScannerFreshness.ShouldHold(ScannerFreshness.FromName(reading.State), clock.GetUtcNow() - startedAt) ? "holding"
        : "armed";

    /// <summary>The freshness reading with the gate's status.</summary>
    public SignatureFreshness Read()
    {
        var reading = monitor.Read();
        return reading with { Gate = Status(reading) };
    }
}

/// <summary>
/// D497: every scan goes through the gate. While it holds, the answer is <see cref="AttachmentScanState.Failed"/> with
/// <see cref="ScannerFreshness.HoldFailure"/> and the file isn't sent to the scanner: support files stay waiting
/// (SupportAttachmentQuarantine keeps them pending without using up attempts), photo uploads are refused as "can't be
/// checked right now" (MediaPipeline's ScanUnavailable), and downloads that need a new scan answer 503.
/// </summary>
public sealed class FreshnessGatedScanner(IAttachmentMalwareScanner inner, ScannerFreshnessGate gate) : IAttachmentMalwareScanner
{
    public string Name => inner.Name;
    public Task<bool> HealthyAsync(CancellationToken cancellationToken = default) => inner.HealthyAsync(cancellationToken);

    public async Task<MalwareScanResult> ScanAsync(Stream content, CancellationToken cancellationToken = default) =>
        await gate.HoldingAsync(cancellationToken)
            ? new MalwareScanResult(AttachmentScanState.Failed, inner.Name, null, null, Failure: ScannerFreshness.HoldFailure)
            : await inner.ScanAsync(content, cancellationToken);
}
