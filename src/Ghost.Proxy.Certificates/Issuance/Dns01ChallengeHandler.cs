using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Ghost.Proxy.Core.Dns;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Certificates.Issuance;

public sealed class Dns01ChallengeHandler : IAcmeChallengeHandler
{
    private readonly IDnsProvider _dnsProvider;
    private readonly ILogger<Dns01ChallengeHandler> _logger;
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _activeTxtValues = new(StringComparer.OrdinalIgnoreCase);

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
        var activeValues = _activeTxtValues.GetOrAdd(recordName, _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal));
        activeValues.TryAdd(txtValue, 0);

        _logger.LogInformation("DNS-01 challenge: writing TXT record '{RecordName}'.", recordName);
        _logger.LogDebug("DNS-01 challenge TXT value for '{RecordName}': {Value}", recordName, txtValue);

        await _dnsProvider.SetTxtRecordsAsync(recordName, activeValues.Keys.Order(StringComparer.Ordinal).ToArray(), cancellationToken);
    }

    public async Task CleanupAsync(AcmeChallengeInfo challenge, CancellationToken cancellationToken = default)
    {
        var recordName = RecordName(challenge.Hostname);
        var txtValue = ComputeTxtValue(challenge.KeyAuthorization);

        try
        {
            await _dnsProvider.DeleteTxtRecordsAsync(recordName, [txtValue], cancellationToken);
            _logger.LogDebug("DNS-01 challenge: removed TXT record '{RecordName}'.", recordName);
        }
        finally
        {
            if (_activeTxtValues.TryGetValue(recordName, out var activeValues))
            {
                activeValues.TryRemove(txtValue, out _);
                if (activeValues.IsEmpty)
                    _activeTxtValues.TryRemove(recordName, out _);
            }
        }
    }

    internal static string RecordName(string hostname) =>
        $"_acme-challenge.{hostname}";

    // RFC 8555 section 8.4: the TXT value is base64url(sha256(keyAuthorization)).
    internal static string ComputeTxtValue(string keyAuthorization)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(keyAuthorization));
        return Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}