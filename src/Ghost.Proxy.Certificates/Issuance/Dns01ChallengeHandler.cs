using System.Security.Cryptography;
using System.Text;
using Ghost.Proxy.Core.Dns;

namespace Ghost.Proxy.Certificates.Issuance;

public sealed class Dns01ChallengeHandler : IAcmeChallengeHandler
{
    private readonly IDnsProvider _dnsProvider;

    public Dns01ChallengeHandler(IDnsProvider dnsProvider) =>
        _dnsProvider = dnsProvider;

    public CertificateChallengeType ChallengeType => CertificateChallengeType.Dns01;

    public async Task PrepareAsync(AcmeChallengeInfo challenge, CancellationToken cancellationToken = default) =>
        await _dnsProvider.SetTxtRecordsAsync(
            RecordName(challenge.Hostname),
            [ComputeTxtValue(challenge.KeyAuthorization)],
            cancellationToken);

    public Task CleanupAsync(AcmeChallengeInfo challenge, CancellationToken cancellationToken = default) =>
        _dnsProvider.DeleteTxtRecordsAsync(
            RecordName(challenge.Hostname),
            [ComputeTxtValue(challenge.KeyAuthorization)],
            cancellationToken);

    private static string RecordName(string hostname) =>
        $"_acme-challenge.{hostname}";

    // RFC 8555 section 8.4: the TXT value is base64url(sha256(keyAuthorization)).
    private static string ComputeTxtValue(string keyAuthorization)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(keyAuthorization));
        return Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}