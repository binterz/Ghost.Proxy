using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Certificates.ServiceBus;

public sealed class LocalCertificateWorkPublisher(CertificateWorker worker, ILogger<LocalCertificateWorkPublisher> logger) : ICertificateWorkPublisher
{
    public Task PublishAsync(CertificateWorkItem workItem, CancellationToken cancellationToken = default)
    {
        // Fire-and-forget: issuance (ACME order + DNS propagation) can outlive the
        // caller's request, so the work item must not be cancelled with it.
        _ = Task.Run(async () =>
        {
            try
            {
                await worker.ProcessWorkItemAsync(workItem, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Unhandled error processing certificate work item '{Action}'.", workItem.Action);
            }
        });

        return Task.CompletedTask;
    }
}