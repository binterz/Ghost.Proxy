using Ghost.Proxy.Certificates.ServiceBus;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Certificates.Hosting;

public sealed class CertificateWorkPublishHostedService : IHostedService
{
    private readonly ICertificateWorkPublisher _publisher;
    private readonly ILogger<CertificateWorkPublishHostedService> _logger;

    public CertificateWorkPublishHostedService(
        ICertificateWorkPublisher publisher,
        ILogger<CertificateWorkPublishHostedService> logger)
    {
        _publisher = publisher;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _publisher.PublishAsync(
                new CertificateWorkItem(CertificateWorkActions.Reconcile, null, DateTimeOffset.UtcNow),
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to publish the initial certificate reconciliation work item.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) =>
        Task.CompletedTask;
}