namespace Ghost.Proxy.Certificates.Issuance;

public sealed class Http01ChallengeHandler : IAcmeChallengeHandler
{
    private readonly IHttp01ChallengeStore _store;

    public Http01ChallengeHandler(IHttp01ChallengeStore store) =>
        _store = store;

    public CertificateChallengeType ChallengeType => CertificateChallengeType.Http01;

    public Task PrepareAsync(AcmeChallengeInfo challenge, CancellationToken cancellationToken = default)
    {
        _store.Set(challenge.Token, challenge.KeyAuthorization);
        return Task.CompletedTask;
    }

    public Task CleanupAsync(AcmeChallengeInfo challenge, CancellationToken cancellationToken = default)
    {
        _store.Remove(challenge.Token);
        return Task.CompletedTask;
    }
}