using Ghost.Proxy.Core.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ghost.Proxy.Certificates.Hosting;

public sealed class CertificateHostedService : BackgroundService
{
    private readonly CertificateWorker _worker;
    private readonly CertificateOptions _options;
    private readonly SettingsService _settings;
    private readonly ILogger<CertificateHostedService> _logger;

    public CertificateHostedService(
        CertificateWorker worker,
        IOptions<CertificateOptions> options,
        SettingsService settings,
        ILogger<CertificateHostedService> logger)
    {
        _worker = worker;
        _options = options.Value;
        _settings = settings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Certificate reconciliation loop started (configured interval: {Minutes} minute(s)).",
            _options.ReconcileIntervalMinutes);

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
                var delay = await GetReconcileDelayAsync(stoppingToken);
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<TimeSpan> GetReconcileDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            var overrides = await _settings.GetOverridesAsync(cancellationToken);
            var minutes = overrides?.ReconcileIntervalMinutes ?? _options.ReconcileIntervalMinutes;
            return TimeSpan.FromMinutes(Math.Max(1, minutes));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read the reconcile interval from settings; using the configured value.");
            return TimeSpan.FromMinutes(Math.Max(1, _options.ReconcileIntervalMinutes));
        }
    }
}