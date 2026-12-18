namespace Ghost.Proxy.Certificates.Issuance;

public interface IAcmeChallengeHandler
{
    CertificateChallengeType ChallengeType { get; }

    Task PrepareAsync(AcmeChallengeInfo challenge, CancellationToken cancellationToken = default);

    Task CleanupAsync(AcmeChallengeInfo challenge, CancellationToken cancellationToken = default);
}

public sealed record AcmeChallengeInfo(string Hostname, string Token, string KeyAuthorization);