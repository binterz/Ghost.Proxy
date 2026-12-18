namespace Ghost.Proxy.Core.Certificates;

public class ManagedCertificate
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Hostname { get; set; } = string.Empty;

    public CertificateStatus Status { get; set; } = CertificateStatus.Pending;

    public DateTime? IssuedAt { get; set; }

    public DateTime? ExpiresAt { get; set; }

    public string? SerialNumber { get; set; }

    public string? LastError { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}