using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Ghost.Proxy.Certificates.Hosting;

public sealed class CertificateTlsRefreshHostedService : BackgroundService
{
    private readonly SniCertificateSelector _selector;
    private readonly CertificateOptions _options;

    public CertificateTlsRefreshHostedService(SniCertificateSelector selector, IOptions<CertificateOptions> options)
    {
        _selector = selector;
        _options = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _selector.RefreshAsync(stoppingToken);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, _options.Tls.RefreshIntervalSeconds)));

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await _selector.RefreshAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }
}