using System.Diagnostics.Metrics;

namespace Ghost.Proxy.Core.Observability;

/// <summary>
/// Application-defined metrics for Ghost.Proxy, exported through the OpenTelemetry
/// pipeline configured in the composition roots. The meter is subscribed by name
/// (<see cref="MeterName"/>); when no OpenTelemetry provider is configured (e.g. unit
/// tests) the instruments are harmless no-ops.
/// </summary>
public sealed class GhostProxyMetrics : IDisposable
{
    public const string MeterName = "Ghost.Proxy";

    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _certificateIssuance;
    private readonly ObservableGauge<long> _hostRuleCount;
    private long _hostRuleCountValue;

    public GhostProxyMetrics()
    {
        _certificateIssuance = _meter.CreateCounter<long>(
            "ghost.proxy.certificates.issuance",
            unit: "{certificate}",
            description: "Certificate issuance outcomes.");

        _hostRuleCount = _meter.CreateObservableGauge<long>(
            "ghost.proxy.hostrules.count",
            () => _hostRuleCountValue,
            unit: "{rule}",
            description: "Host rules currently loaded into the proxy configuration.");
    }

    public void RecordCertificateIssued() =>
        _certificateIssuance.Add(1, new KeyValuePair<string, object?>("outcome", "issued"));

    public void RecordCertificateFailed() =>
        _certificateIssuance.Add(1, new KeyValuePair<string, object?>("outcome", "failed"));

    public void SetHostRuleCount(int count) => _hostRuleCountValue = count;

    public void Dispose() => _meter.Dispose();
}