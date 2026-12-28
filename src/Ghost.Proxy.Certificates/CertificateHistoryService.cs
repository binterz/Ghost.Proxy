using Ghost.Proxy.Core.Certificates;
using Ghost.Proxy.Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Certificates;

/// <summary>
/// Append-only write and read access to the certificate request/issuance history
/// (<see cref="CertificateEvent"/>). Events are recorded as certificates move through their
/// lifecycle so the full timeline — requested, processing, issued/failed, forced retries,
/// deletion — can be reviewed from the database and management UI without external logs.
/// </summary>
public sealed class CertificateHistoryService
{
    private const int MaxMessageLength = 4000;

    private readonly IDbContextFactory<GhostProxyDbContext> _contextFactory;
    private readonly ILogger<CertificateHistoryService> _logger;

    public CertificateHistoryService(
        IDbContextFactory<GhostProxyDbContext> contextFactory,
        ILogger<CertificateHistoryService> logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    /// <summary>
    /// Appends a single history event on a best-effort basis: a failure to record is logged and
    /// swallowed so history logging can never break (or roll back) the certificate operation it
    /// accompanies. Reads (<see cref="GetRecentAsync"/>/<see cref="GetForCertificateAsync"/>) do
    /// propagate errors — the UI needs to know when history cannot be loaded.
    /// </summary>
    public async Task RecordAsync(
        Guid certificateId,
        string hostname,
        CertificateEventType eventType,
        string? message = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
            db.CertificateEvents.Add(new CertificateEvent
            {
                CertificateId = certificateId,
                Hostname = hostname,
                EventType = eventType,
                Timestamp = DateTime.UtcNow,
                Message = Truncate(message),
            });
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to record certificate history event '{EventType}' for '{Hostname}'.",
                eventType, hostname);
        }
    }

    /// <summary>The most recent events across all certificates, newest first.</summary>
    public async Task<IReadOnlyList<CertificateEvent>> GetRecentAsync(
        int limit = 500,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.CertificateEvents
            .AsNoTracking()
            .OrderByDescending(e => e.Timestamp)
            .ThenByDescending(e => e.Id)
            .Take(Math.Max(1, limit))
            .ToListAsync(cancellationToken);
    }

    /// <summary>The full history for one certificate, newest first.</summary>
    public async Task<IReadOnlyList<CertificateEvent>> GetForCertificateAsync(
        Guid certificateId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.CertificateEvents
            .AsNoTracking()
            .Where(e => e.CertificateId == certificateId)
            .OrderByDescending(e => e.Timestamp)
            .ThenByDescending(e => e.Id)
            .ToListAsync(cancellationToken);
    }

    private static string? Truncate(string? message)
    {
        if (string.IsNullOrEmpty(message))
            return null;
        return message.Length <= MaxMessageLength
            ? message
            : string.Concat(message.AsSpan(0, MaxMessageLength - 3), "...");
    }
}