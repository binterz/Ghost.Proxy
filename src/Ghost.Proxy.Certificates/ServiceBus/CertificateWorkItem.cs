namespace Ghost.Proxy.Certificates.ServiceBus;

public static class CertificateWorkActions
{
    public const string Reconcile = "reconcile";
    public const string Issue = "issue";
}

public sealed record CertificateWorkItem(string Action, Guid? CertificateId, DateTimeOffset EnqueuedAt);