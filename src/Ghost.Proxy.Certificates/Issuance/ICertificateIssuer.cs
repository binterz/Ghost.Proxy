namespace Ghost.Proxy.Certificates.Issuance;

public interface ICertificateIssuer
{
    Task<CertificateIssueResult> IssueAsync(string hostname, CancellationToken cancellationToken = default);
}

public sealed record CertificateIssueResult(byte[] Pfx, DateTime ExpiresAt, string SerialNumber);