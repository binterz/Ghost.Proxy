using System.Security.Cryptography;
using System.Text;
using Ghost.Proxy.Core.Dns;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Certificates.Issuance;

public sealed class Dns01ChallengeHandler : IAcmeChallengeHandler
{
    private readonly IDnsProvider _dnsProvider;
    private readonly ILogger<Dns01ChallengeHandler> _logger;

    public Dns01ChallengeHandler(IDnsProvider dnsProvider, ILogger<Dns01ChallengeHandler> logger)
    {
        _dnsProvider = dnsProvider;
        _logger = logger;
    }

    public CertificateChallengeType ChallengeType => CertificateChallengeType.Dns01;

    public async Task PrepareAsync(AcmeChallengeInfo challenge, CancellationToken cancellationToken = default)
    {
        var recordName = RecordName(challenge.Hostname);
        var txtValue = ComputeTxtValue(challenge.KeyAuthorization);

        _logger.LogInformation("DNS-01 challenge: writing TXT record '{RecordName}'.", recordName);
        _logger.LogDebug("DNS-01 challenge TXT value for '{RecordName}': {Value}", recordName, txtValue);

        await _dnsProvider.SetTxtRecordsAsync(recordName, [txtValue], cancellationToken);
    }

    public async Task CleanupAsync(AcmeChallengeInfo challenge, CancellationToken cancellationToken = default)
    {
        var recordName = RecordName(challenge.Hostname);

        await _dnsProvider.DeleteTxtRecordsAsync(recordName, [ComputeTxtValue(challenge.KeyAuthorization)], cancellationToken);
        _logger.LogDebug("DNS-01 challenge: removed TXT record '{RecordName}'.", recordName);
    }

    private static string RecordName(string hostname) =>
        $"_acme-challenge.{hostname}";

    // RFC 8555 section 8.4: the TXT value is base64url(sha256(keyAuthorization)).
    private static string ComputeTxtValue(string keyAuthorization)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(keyAuthorization));
        return Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}