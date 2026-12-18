using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ghost.Proxy.Certificates.Hosting;

public sealed class CertificateHostedService : BackgroundService
{
    private readonly CertificateWorker _worker;
    private readonly CertificateOptions _options;
    private readonly ILogger<CertificateHostedService> _logger;

    public CertificateHostedService(
        CertificateWorker worker,
        IOptions<CertificateOptions> options,
        ILogger<CertificateHostedService> logger)
    {
        _worker = worker;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, _options.ReconcileIntervalMinutes)));

        while (true)
        {
            try
            {
                await _worker.ReconcileAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Certificate reconciliation pass failed.");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                    break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}