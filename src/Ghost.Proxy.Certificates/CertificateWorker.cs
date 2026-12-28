using Ghost.Proxy.Certificates.Issuance;
using Ghost.Proxy.Certificates.ServiceBus;
using Ghost.Proxy.Certificates.Storage;
using Ghost.Proxy.Core.Certificates;
using Ghost.Proxy.Core.Observability;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Certificates;

public sealed class CertificateWorker
{
    private readonly CertificateService _service;
    private readonly ICertificateIssuer _issuer;
    private readonly ICertificateStore _store;
    private readonly CertificateHistoryService _history;
    private readonly ILogger<CertificateWorker> _logger;
    private readonly GhostProxyMetrics _metrics;

    public CertificateWorker(
        CertificateService service,
        ICertificateIssuer issuer,
        ICertificateStore store,
        CertificateHistoryService history,
        ILogger<CertificateWorker> logger,
        GhostProxyMetrics metrics)
    {
        _service = service;
        _issuer = issuer;
        _store = store;
        _history = history;
        _logger = logger;
        _metrics = metrics;
    }

    public async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        var due = await _service.GetDueAsync(cancellationToken);
        if (due.Count == 0)
        {
            _logger.LogDebug("Certificate reconciliation found no due certificates.");
            return;
        }

        _logger.LogInformation("Certificate reconciliation found {Count} certificate(s) to process.", due.Count);

        foreach (var certificate in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ProcessAsync(certificate, cancellationToken);
        }
    }

    public async Task ProcessWorkItemAsync(CertificateWorkItem workItem, CancellationToken cancellationToken)
    {
        switch (workItem.Action)
        {
            case CertificateWorkActions.Reconcile:
                await ReconcileAsync(cancellationToken);
                break;

            case CertificateWorkActions.Issue:
                if (workItem.CertificateId is not { } id)
                {
                    _logger.LogWarning("Certificate work item '{Action}' is missing a certificate id.", workItem.Action);
                    break;
                }

                var certificate = await _service.GetAsync(id, cancellationToken);
                if (certificate is null)
                {
                    _logger.LogWarning("Certificate work item references unknown certificate '{CertificateId}'.", id);
                    break;
                }

                await ProcessAsync(certificate, cancellationToken);
                break;

            default:
                _logger.LogWarning("Unknown certificate work action '{Action}'.", workItem.Action);
                break;
        }
    }

    private async Task ProcessAsync(ManagedCertificate certificate, CancellationToken cancellationToken)
    {
        if (!await _service.TryMarkRenewingAsync(certificate.Id, cancellationToken))
        {
            _logger.LogDebug("Certificate '{Hostname}' was already claimed; skipping.", certificate.Hostname);
            return;
        }

        _logger.LogInformation("Processing certificate '{Hostname}' ({Id}).", certificate.Hostname, certificate.Id);
        await _history.RecordAsync(certificate.Id, certificate.Hostname, CertificateEventType.Processing,
            cancellationToken: cancellationToken);

        try
        {
            var result = await _issuer.IssueAsync(certificate.Hostname, cancellationToken);
            await _store.SaveAsync(certificate.Hostname, result.Pfx, cancellationToken);
            await _service.MarkIssuedAsync(certificate.Id, result.ExpiresAt, result.SerialNumber, cancellationToken);

            await _history.RecordAsync(certificate.Id, certificate.Hostname, CertificateEventType.Issued,
                $"Issued; expires {result.ExpiresAt:yyyy-MM-dd HH:mm} UTC; serial {result.SerialNumber}.",
                cancellationToken);
            _metrics.RecordCertificateIssued();
            _logger.LogInformation(
                "Issued certificate for '{Hostname}' (expires {ExpiresAt:o}).",
                certificate.Hostname,
                result.ExpiresAt);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Certificate issuance failed for '{Hostname}'.", certificate.Hostname);
            await _service.MarkFailedAsync(certificate.Id, ex.Message, cancellationToken);
            await _history.RecordAsync(certificate.Id, certificate.Hostname, CertificateEventType.Failed,
                ex.Message, cancellationToken);
            _metrics.RecordCertificateFailed();
        }
    }
}