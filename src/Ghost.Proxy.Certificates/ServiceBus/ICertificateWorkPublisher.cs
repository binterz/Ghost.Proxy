namespace Ghost.Proxy.Certificates.ServiceBus;

public interface ICertificateWorkPublisher
{
    Task PublishAsync(CertificateWorkItem workItem, CancellationToken cancellationToken = default);
}

public sealed class NullCertificateWorkPublisher : ICertificateWorkPublisher
{
    public Task PublishAsync(CertificateWorkItem workItem, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}