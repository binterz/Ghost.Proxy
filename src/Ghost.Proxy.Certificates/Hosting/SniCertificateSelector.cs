using System.Security.Cryptography.X509Certificates;
using Ghost.Proxy.Certificates.Storage;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Certificates.Hosting;

public sealed class SniCertificateSelector
{
    private readonly ICertificateStore _store;
    private readonly ILogger<SniCertificateSelector> _logger;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly TimeSpan _missReloadInterval = TimeSpan.FromSeconds(5);

    private volatile IReadOnlyDictionary<string, X509Certificate2> _certificates =
        new Dictionary<string, X509Certificate2>(StringComparer.OrdinalIgnoreCase);

    private DateTimeOffset _lastMissReloadAt = DateTimeOffset.MinValue;

    public SniCertificateSelector(ICertificateStore store, ILogger<SniCertificateSelector> logger)
    {
        _store = store;
        _logger = logger;
    }

    public X509Certificate2? Select(string? hostname)
    {
        if (string.IsNullOrWhiteSpace(hostname))
            return null;

        var normalized = hostname.Trim().TrimEnd('.').ToLowerInvariant();

        if (_certificates.TryGetValue(normalized, out var certificate))
            return certificate;

        // A certificate may have been issued since the last refresh; retry rate-limited.
        var now = DateTimeOffset.UtcNow;
        if (now - _lastMissReloadAt >= _missReloadInterval)
        {
            _lastMissReloadAt = now;
            RefreshAsync(CancellationToken.None).GetAwaiter().GetResult();

            if (_certificates.TryGetValue(normalized, out certificate))
                return certificate;
        }

        return null;
    }

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await _refreshGate.WaitAsync(cancellationToken);
        try
        {
            var certificates = await _store.LoadAllAsync(cancellationToken);
            _certificates = certificates;

            if (certificates.Count > 0)
                _logger.LogDebug("SNI certificate selector holds {Count} certificate(s).", certificates.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to refresh the SNI certificate snapshot.");
        }
        finally
        {
            _refreshGate.Release();
        }
    }
}