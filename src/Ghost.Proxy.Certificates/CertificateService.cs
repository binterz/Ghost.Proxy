using System.Linq.Expressions;
using Ghost.Proxy.Certificates.Storage;
using Ghost.Proxy.Core.Certificates;
using Ghost.Proxy.Core.Persistence;
using Ghost.Proxy.Core.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ghost.Proxy.Certificates;

public sealed class CertificateService
{
    private const int MaxErrorLength = 4000;

    private readonly IDbContextFactory<GhostProxyDbContext> _contextFactory;
    private readonly ICertificateStore _store;
    private readonly CertificateOptions _options;
    private readonly SettingsService _settings;
    private readonly CertificateHistoryService _history;
    private readonly ILogger<CertificateService> _logger;

    public CertificateService(
        IDbContextFactory<GhostProxyDbContext> contextFactory,
        ICertificateStore store,
        IOptions<CertificateOptions> options,
        SettingsService settings,
        CertificateHistoryService history,
        ILogger<CertificateService> logger)
    {
        _contextFactory = contextFactory;
        _store = store;
        _options = options.Value;
        _settings = settings;
        _history = history;
        _logger = logger;
    }

    public async Task<IReadOnlyList<ManagedCertificate>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.ManagedCertificates
            .AsNoTracking()
            .OrderBy(c => c.Hostname)
            .ToListAsync(cancellationToken);
    }

    public async Task<ManagedCertificate?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.ManagedCertificates.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
    }

    public async Task<ManagedCertificate> RequestAsync(string hostname, CancellationToken cancellationToken = default)
    {
        if (!HostnameValidator.IsValid(hostname))
            throw new ArgumentException($"'{hostname}' is not a valid hostname.", nameof(hostname));

        var normalized = HostnameValidator.Normalize(hostname);
        _logger.LogInformation("Certificate requested for '{Hostname}'.", normalized);

        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var existing = await db.ManagedCertificates.FirstOrDefaultAsync(c => c.Hostname == normalized, cancellationToken);
        if (existing is not null)
        {
            if (existing.Status is CertificateStatus.Pending or CertificateStatus.Renewing)
                return existing;

            var previousStatus = existing.Status;
            existing.Status = CertificateStatus.Pending;
            existing.LastError = null;
            existing.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            await _history.RecordAsync(existing.Id, existing.Hostname, CertificateEventType.Requested,
                $"Re-requested (previously {previousStatus}).", cancellationToken);
            return existing;
        }

        var certificate = new ManagedCertificate { Hostname = normalized };
        db.ManagedCertificates.Add(certificate);
        await db.SaveChangesAsync(cancellationToken);
        await _history.RecordAsync(certificate.Id, certificate.Hostname, CertificateEventType.Requested,
            cancellationToken: cancellationToken);
        return certificate;
    }

    public async Task<bool> ForceRetryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var certificate = await db.ManagedCertificates.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (certificate is null)
            return false;

        var now = DateTime.UtcNow;
        var inProgress = certificate.Status is CertificateStatus.Pending
            || (certificate.Status == CertificateStatus.Renewing && certificate.UpdatedAt >= StaleRenewingBefore(now));
        if (inProgress)
            return false;

        certificate.Status = CertificateStatus.Pending;
        certificate.LastError = null;
        certificate.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await _history.RecordAsync(certificate.Id, certificate.Hostname, CertificateEventType.RetryForced,
            cancellationToken: cancellationToken);

        _logger.LogInformation("Forced retry for certificate '{Hostname}' ({Id}).", certificate.Hostname, certificate.Id);
        return true;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var certificate = await db.ManagedCertificates.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (certificate is null)
            return false;

        db.ManagedCertificates.Remove(certificate);
        await db.SaveChangesAsync(cancellationToken);
        await _history.RecordAsync(certificate.Id, certificate.Hostname, CertificateEventType.Deleted,
            cancellationToken: cancellationToken);
        await _store.DeleteAsync(certificate.Hostname, cancellationToken);

        _logger.LogInformation("Certificate for '{Hostname}' deleted.", certificate.Hostname);
        return true;
    }

    public async Task<IReadOnlyList<ManagedCertificate>> GetDueAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var duePredicate = await BuildDuePredicateAsync(cancellationToken);
        return await db.ManagedCertificates
            .AsNoTracking()
            .Where(duePredicate)
            .OrderBy(c => c.UpdatedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> TryMarkRenewingAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var duePredicate = await BuildDuePredicateAsync(cancellationToken);

        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var affected = await db.ManagedCertificates
            .Where(c => c.Id == id)
            .Where(duePredicate)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(c => c.Status, CertificateStatus.Renewing)
                .SetProperty(c => c.UpdatedAt, now), cancellationToken);

        return affected > 0;
    }

    public async Task MarkIssuedAsync(Guid id, DateTime expiresAt, string serialNumber, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;

        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        await db.ManagedCertificates
            .Where(c => c.Id == id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(c => c.Status, CertificateStatus.Issued)
                .SetProperty(c => c.IssuedAt, now)
                .SetProperty(c => c.ExpiresAt, expiresAt)
                .SetProperty(c => c.SerialNumber, serialNumber)
                .SetProperty(c => c.LastError, (string?)null)
                .SetProperty(c => c.UpdatedAt, now), cancellationToken);
    }

    public async Task MarkFailedAsync(Guid id, string error, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var truncated = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error;

        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        await db.ManagedCertificates
            .Where(c => c.Id == id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(c => c.Status, CertificateStatus.Failed)
                .SetProperty(c => c.LastError, truncated)
                .SetProperty(c => c.UpdatedAt, now), cancellationToken);
    }

    private DateTime StaleRenewingBefore(DateTime now) =>
        now.AddMinutes(-(Math.Max(1, _options.ValidationTimeoutMinutes) + 5));

    private async Task<Expression<Func<ManagedCertificate, bool>>> BuildDuePredicateAsync(CancellationToken cancellationToken)
    {
        var overrides = await _settings.GetOverridesAsync(cancellationToken);
        var renewalThresholdDays = overrides?.RenewalThresholdDays ?? _options.RenewalThresholdDays;

        var now = DateTime.UtcNow;
        var renewalThreshold = now.AddDays(Math.Max(0, renewalThresholdDays));
        var staleRenewingBefore = StaleRenewingBefore(now);

        return c => c.Status == CertificateStatus.Pending
            || (c.Status == CertificateStatus.Issued && c.ExpiresAt != null && c.ExpiresAt <= renewalThreshold)
            || (c.Status == CertificateStatus.Renewing && c.UpdatedAt < staleRenewingBefore);
    }
}